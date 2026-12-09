using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Models.Entities;
using Services.Rag;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Services.Bitbucket;
using Services.BitbucketConnectService;
using System.Net.Http.Headers;
using Models.DTOs;

namespace Services.BitbucketApiClient
{
    public class BitbucketApiClient : IBitbucketApiClient
    {
        private static readonly string[] HookEvents =
            { "pullrequest:created", "pullrequest:updated", "pullrequest:fulfilled", "pullrequest:rejected", "repo:push" };

        private readonly IHttpClientFactory _http;
        private readonly BitbucketOptions _opt;
        private readonly ILogger<BitbucketApiClient> _log;

        public BitbucketApiClient(IHttpClientFactory http, IOptions<BitbucketOptions> opt, ILogger<BitbucketApiClient> log)
        {
            _http = http; _opt = opt.Value; _log = log;
        }

        private string Api(string path) => $"{_opt.ApiBaseUrl.TrimEnd('/')}{path}";

        private async Task<(HttpStatusCode Status, string Body)> SendAsync(
            HttpMethod method, string url, string? token, object? body, CancellationToken ct, string accept = "application/json")
        {
            var json = body is null ? null : JsonSerializer.Serialize(body);
            return await HttpRetry.SendAsync(_http, () =>
            {
                var req = new HttpRequestMessage(method, url);
                if (token != null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                req.Headers.Accept.ParseAdd(accept);
                if (json != null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                return req;
            }, _log, ct);
        }

        private static void Ensure((HttpStatusCode Status, string Body) r, string what)
        {
            if ((int)r.Status >= 400)
                throw new BitbucketApiException((int)r.Status, $"Bitbucket {what} failed {(int)r.Status}: {HttpRetry.Truncate(r.Body, 300)}");
        }

        // ── OAuth ────────────────────────────────────────────────────────────────

        private async Task<BbTokenResponse> TokenRequestAsync(Dictionary<string, string> form, CancellationToken ct)
        {
            var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_opt.ClientId}:{_opt.ClientSecret}"));
            var (status, body) = await HttpRetry.SendAsync(_http, () =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, $"{_opt.SiteUrl.TrimEnd('/')}/site/oauth2/access_token")
                {
                    Content = new FormUrlEncodedContent(form)
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
                return req;
            }, _log, ct, maxAttempts: 2);

            if ((int)status >= 400)
                throw new BitbucketApiException((int)status, $"Bitbucket token request failed {(int)status}: {HttpRetry.Truncate(body, 200)}");

            using var doc = JsonDocument.Parse(body);
            var r = doc.RootElement;
            return new BbTokenResponse(
                r.GetProperty("access_token").GetString() ?? throw new BitbucketApiException(500, "No access_token in response"),
                BitbucketJson.Str(r, "refresh_token"),
                r.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var sec) ? sec : 7200,
                BitbucketJson.Str(r, "scopes"));
        }

        public Task<BbTokenResponse> ExchangeCodeAsync(string code, CancellationToken ct = default) =>
            TokenRequestAsync(new() { ["grant_type"] = "authorization_code", ["code"] = code }, ct);

        public Task<BbTokenResponse> RefreshAsync(string refreshToken, CancellationToken ct = default) =>
            TokenRequestAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken }, ct);

        // ── user / repositories ──────────────────────────────────────────────────

        public async Task<BbUser> GetCurrentUserAsync(string token, CancellationToken ct = default)
        {
            var r = await SendAsync(HttpMethod.Get, Api("/user"), token, null, ct);
            Ensure(r, "get user");
            using var doc = JsonDocument.Parse(r.Body);
            var u = doc.RootElement;
            return new BbUser(
                ProviderIds.NormalizeUuid(BitbucketJson.Str(u, "uuid") ?? ""),
                BitbucketJson.Str(u, "nickname") ?? BitbucketJson.Str(u, "display_name") ?? "bitbucket-user",
                BitbucketJson.Str(u, "display_name") ?? "",
                BitbucketJson.Str(u, "links", "avatar", "href"));
        }

        // role=admin: only repositories where the user can create webhooks
        public async Task<List<BbRepo>> ListAdminRepositoriesAsync(string token, CancellationToken ct = default)
        {
            var result = new List<BbRepo>();
            string? url = Api("/repositories?role=admin&pagelen=100&sort=-updated_on");

            for (var page = 0; page < 5 && url != null; page++)      // max 500 repositories
            {
                var r = await SendAsync(HttpMethod.Get, url, token, null, ct);
                Ensure(r, "list repositories");
                using var doc = JsonDocument.Parse(r.Body);
                if (doc.RootElement.TryGetProperty("values", out var values))
                    foreach (var v in values.EnumerateArray()) result.Add(BitbucketJson.ParseRepo(v));
                url = BitbucketJson.Str(doc.RootElement, "next");
            }
            return result;
        }

        // ── webhooks ─────────────────────────────────────────────────────────────

        public async Task<string> CreateWebhookAsync(string token, string fullName, string url, string secret, CancellationToken ct = default)
        {
            var r = await SendAsync(HttpMethod.Post, Api($"/repositories/{fullName}/hooks"), token, new
            {
                description = "AI Code Reviewer",
                url,
                active = true,
                secret,
                events = HookEvents
            }, ct);
            Ensure(r, "create webhook");
            using var doc = JsonDocument.Parse(r.Body);
            return BitbucketJson.Str(doc.RootElement, "uuid") ?? throw new BitbucketApiException(500, "Webhook uuid missing");
        }

        public async Task DeleteWebhookAsync(string token, string fullName, string hookUuid, CancellationToken ct = default)
        {
            var r = await SendAsync(HttpMethod.Delete, Api($"/repositories/{fullName}/hooks/{Uri.EscapeDataString(hookUuid)}"), token, null, ct);
            if (r.Status != HttpStatusCode.NotFound) Ensure(r, "delete webhook");
        }

        // ── pull requests ────────────────────────────────────────────────────────

        public async Task<BbPullRequest?> GetPullRequestAsync(string token, string fullName, int id, CancellationToken ct = default)
        {
            var r = await SendAsync(HttpMethod.Get, Api($"/repositories/{fullName}/pullrequests/{id}"), token, null, ct);
            if (r.Status == HttpStatusCode.NotFound) return null;
            Ensure(r, "get pull request");
            using var doc = JsonDocument.Parse(r.Body);
            return BitbucketJson.ParsePullRequest(doc.RootElement);
        }

        public async Task<List<BbPullRequest>> ListOpenPullRequestsAsync(string token, string fullName, CancellationToken ct = default)
        {
            var result = new List<BbPullRequest>();
            string? url = Api($"/repositories/{fullName}/pullrequests?state=OPEN&pagelen=50");

            for (var page = 0; page < 4 && url != null; page++)      // max 200 open PRs
            {
                var r = await SendAsync(HttpMethod.Get, url, token, null, ct);
                Ensure(r, "list pull requests");
                using var doc = JsonDocument.Parse(r.Body);
                if (doc.RootElement.TryGetProperty("values", out var values))
                    foreach (var v in values.EnumerateArray()) result.Add(BitbucketJson.ParsePullRequest(v));
                url = BitbucketJson.Str(doc.RootElement, "next");
            }
            return result;
        }

        // unified diff of the whole PR (Bitbucket answers with a redirect; HttpClient follows it)
        public async Task<string> GetPullRequestDiffAsync(string token, string fullName, int id, CancellationToken ct = default)
        {
            var r = await SendAsync(HttpMethod.Get, Api($"/repositories/{fullName}/pullrequests/{id}/diff"), token, null, ct, accept: "text/plain");
            Ensure(r, "get pull request diff");
            return r.Body;
        }

        public async Task<long?> PostCommentAsync(string token, string fullName, int prId, string markdown, BbInline? inline, CancellationToken ct = default)
        {
            object body = inline is null
                ? new { content = new { raw = markdown } }
                : new { content = new { raw = markdown }, inline = new { path = inline.Path, to = inline.To } };

            var r = await SendAsync(HttpMethod.Post, Api($"/repositories/{fullName}/pullrequests/{prId}/comments"), token, body, ct);
            if ((int)r.Status >= 400)
            {
                _log.LogWarning("Bitbucket comment rejected {Status} (inline={Inline}): {Body}",
                    (int)r.Status, inline != null, HttpRetry.Truncate(r.Body, 200));
                return null;
            }
            using var doc = JsonDocument.Parse(r.Body);
            return doc.RootElement.TryGetProperty("id", out var id) && id.TryGetInt64(out var v) ? v : 0;
        }

        public async Task PostBuildStatusAsync(string token, string fullName, string commitHash, string state, string key,
            string name, string url, string description, CancellationToken ct = default)
        {
            var r = await SendAsync(HttpMethod.Post, Api($"/repositories/{fullName}/commit/{commitHash}/statuses/build"), token,
                new { key, state, name, url, description }, ct);
            if ((int)r.Status >= 400)
                _log.LogWarning("Bitbucket build status failed {Status}: {Body}", (int)r.Status, HttpRetry.Truncate(r.Body, 200));
        }

        public async Task<string?> ResolveCommitHashAsync(string token, string fullName, string revision, CancellationToken ct = default)
        {
            var r = await SendAsync(HttpMethod.Get, Api($"/repositories/{fullName}/commit/{Uri.EscapeDataString(revision)}"), token, null, ct);
            if ((int)r.Status >= 400) return null;
            using var doc = JsonDocument.Parse(r.Body);
            return BitbucketJson.Str(doc.RootElement, "hash");
        }
    }

}
