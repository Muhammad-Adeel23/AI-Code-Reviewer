using Microsoft.Extensions.Logging;
using Models.DTOs;
using Repository.Rag;
using Services.Archieve;
using Services.Rag;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Services.RepoSource
{
    public class GitHubRepoSource : IRepoSource
    {
        private readonly IHttpClientFactory _http;
        private readonly ILogger<GitHubRepoSource> _log;

        public GitHubRepoSource(IHttpClientFactory http, ILogger<GitHubRepoSource> log) { _http = http; _log = log; }

        public string Provider => ProviderIds.GitHub;

        private static HttpRequestMessage Request(string url, string token)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.UserAgent.ParseAdd("AICodeReviewer");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            req.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            return req;
        }

        private static string Token(IndexTarget t) =>
            string.IsNullOrEmpty(t.GitHubToken)
                ? throw new InvalidOperationException("Repository owner has no GitHub token (reconnect GitHub).")
                : t.GitHubToken;

        public async Task<string> GetHeadShaAsync(IndexTarget t, CancellationToken ct)
        {
            var token = Token(t);
            var url = $"https://api.github.com/repos/{t.FullName}/commits/{Uri.EscapeDataString(t.DefaultBranch)}";
            var (status, body) = await HttpRetry.SendAsync(_http, () => Request(url, token), _log, ct);
            if ((int)status >= 400)
                throw new InvalidOperationException($"GitHub commits API {(int)status}: {HttpRetry.Truncate(body, 200)}");

            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.GetProperty("sha").GetString()
                   ?? throw new InvalidOperationException("GitHub returned no commit sha");
        }

        public async Task<ArchiveHandle> OpenArchiveAsync(IndexTarget t, string sha, CancellationToken ct)
        {
            var client = _http.CreateClient();
            client.Timeout = Timeout.InfiniteTimeSpan;      // big repos: bounded by the CancellationToken instead

            using var req = Request($"https://api.github.com/repos/{t.FullName}/tarball/{sha}", Token(t));
            var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var code = (int)resp.StatusCode;
                resp.Dispose();
                throw new InvalidOperationException($"GitHub tarball {code}");
            }
            return new ArchiveHandle(resp, await resp.Content.ReadAsStreamAsync(ct));
        }
    }
}
