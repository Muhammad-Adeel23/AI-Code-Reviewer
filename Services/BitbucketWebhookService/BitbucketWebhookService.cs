using Hangfire;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Models.DTOs;
using Repository.BitBucket;
using Repository.GitConnection;
using Services.AiReviewJob;
using Services.BitbucketApiClient;
using Services.Bitbucket;
using Services.BitbucketTokenProvider;
using Services.Rag;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Services.BitbucketWebhookService
{
    public class BitbucketWebhookService : IBitbucketWebhookService
    {
        private readonly IBitbucketRepoRepository _repos;
        private readonly IGitConnectionRepository _connections;
        private readonly IBitbucketApiClient _api;
        private readonly IBitbucketTokenProvider _tokens;
        private readonly RagOptions _rag;
        private readonly ILogger<BitbucketWebhookService> _log;

        public BitbucketWebhookService(IBitbucketRepoRepository repos, IGitConnectionRepository connections,
            IBitbucketApiClient api, IBitbucketTokenProvider tokens, IOptions<RagOptions> rag, ILogger<BitbucketWebhookService> log)
        {
            _repos = repos; _connections = connections; _api = api; _tokens = tokens; _rag = rag.Value; _log = log;
        }

        // Bitbucket: header "X-Hub-Signature: sha256=<hex HMAC-SHA256 of the raw body>", keyed with the webhook secret.
        public bool VerifySignature(string payload, string? signatureHeader, string secret)
        {
            if (string.IsNullOrWhiteSpace(secret) || string.IsNullOrWhiteSpace(signatureHeader)) return false;
            const string prefix = "sha256=";
            if (!signatureHeader.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;

            var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(payload));
            try
            {
                var received = Convert.FromHexString(signatureHeader[prefix.Length..].Trim());
                return CryptographicOperations.FixedTimeEquals(expected, received);
            }
            catch (FormatException) { return false; }
        }

        public async Task ProcessEventAsync(string eventKey, string payload)
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;

            switch (eventKey)
            {
                case "pullrequest:created":
                case "pullrequest:updated":
                    await HandlePullRequestAsync(root);
                    break;
                case "pullrequest:fulfilled":
                    await HandleClosedAsync(root, "Merged");
                    break;
                case "pullrequest:rejected":
                    await HandleClosedAsync(root, "Closed");
                    break;
                case "repo:push":
                    await HandlePushAsync(root);
                    break;
                default:
                    _log.LogDebug("Bitbucket event ignored: {Event}", eventKey);
                    break;
            }
        }

        private async Task<BbRepoRef?> FindRepoAsync(JsonElement root)
        {
            var uuid = BitbucketJson.Str(root, "repository", "uuid");
            if (uuid is null) return null;

            var repo = await _repos.FindByExternalIdAsync(ProviderIds.NormalizeUuid(uuid));
            if (repo is null || !repo.IsActive)
            {
                _log.LogWarning("Bitbucket webhook: repository {Uuid} is not imported / inactive", uuid);
                return null;
            }
            return repo;
        }

        // ── PR created / new commits ─────────────────────────────────────────────

        private async Task HandlePullRequestAsync(JsonElement root)
        {
            var repo = await FindRepoAsync(root);
            if (repo is null || !root.TryGetProperty("pullrequest", out var prJson)) return;

            var bbPr = BitbucketJson.ParsePullRequest(prJson);
            if (!bbPr.State.Equals("OPEN", StringComparison.OrdinalIgnoreCase)) return;

            var token = await _tokens.GetAccessTokenAsync(repo.OwnerUserId);

            // "pullrequest:updated" is also sent for title/reviewer edits; the diff of the pushed commit may lag behind the event
            var fresh = await WaitForHeadAsync(token, repo.FullName, bbPr);

            int? authorUserId = repo.OrganizationId is int org
                ? await _connections.FindOrgMemberAsync(ProviderIds.Bitbucket, fresh.AuthorUuid, org)
                : null;

            var up = await _repos.UpsertPullRequestAsync(new BbPrUpsert(
                repo.Id, fresh.Id, fresh.Title, fresh.Description, fresh.AuthorNickname, fresh.AuthorAvatar, authorUserId,
                fresh.SourceBranch, fresh.DestinationBranch, fresh.HtmlUrl, fresh.SourceHash, fresh.CreatedOn, fresh.UpdatedOn));

            if (!up.HeadChanged)
            {
                _log.LogInformation("Bitbucket PR #{Num}: metadata-only update, no new commit -> no review", fresh.Id);
                return;
            }

            // NEVER review on an empty diff (that is how a fake 100/100 happens): fail loudly instead
            List<Models.Entities.PullRequestFile> files;
            try
            {
                files = global::Services.BitbucketRepositoryService
                        .BitbucketRepositoryService
                        .ToFiles(await _api.GetPullRequestDiffAsync(token, repo.FullName, fresh.Id));
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Bitbucket PR #{Num}: could not load the diff - review NOT queued", fresh.Id);
                await _repos.SetReviewStateAsync(up.PrId, "Failed", true);
                return;
            }

            if (files.Count == 0)
            {
                _log.LogError("Bitbucket PR #{Num}: diff parsed to 0 files - review NOT queued", fresh.Id);
                await _repos.SetReviewStateAsync(up.PrId, "Failed", true);
                return;
            }

            await _repos.ReplaceFilesAsync(up.PrId, files);

            if (!repo.AutoReview)
            {
                await _repos.SetReviewStateAsync(up.PrId, "Pending", true);
                return;
            }

            await _repos.SetReviewStateAsync(up.PrId, "Queued", true);
            var prId = up.PrId;
            BackgroundJob.Enqueue<IAiReviewJob>(j => j.ExecuteAsync(prId, null));
            _log.LogInformation("Bitbucket PR #{Num}: review enqueued ({Files} files)", fresh.Id, files.Count);
        }

        private async Task<BbPullRequest> WaitForHeadAsync(string token, string fullName, BbPullRequest fromEvent)
        {
            var latest = fromEvent;
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    var current = await _api.GetPullRequestAsync(token, fullName, fromEvent.Id);
                    if (current != null)
                    {
                        latest = current;
                        if (string.Equals(current.SourceHash, fromEvent.SourceHash, StringComparison.OrdinalIgnoreCase)) return current;
                    }
                }
                catch (Exception ex) { _log.LogWarning(ex, "Could not re-read PR #{Num}", fromEvent.Id); }

                if (attempt < 3) await Task.Delay(TimeSpan.FromSeconds(2 * attempt));
            }
            return latest;
        }

        // ── merged / declined ────────────────────────────────────────────────────

        private async Task HandleClosedAsync(JsonElement root, string status)
        {
            var repo = await FindRepoAsync(root);
            if (repo is null || !root.TryGetProperty("pullrequest", out var prJson)) return;

            var bbPr = BitbucketJson.ParsePullRequest(prJson);
            await _repos.SetStatusAsync(repo.Id, bbPr.Id, status, status == "Merged" ? DateTime.UtcNow : null);
        }

        // ── push to default branch -> refresh the vector index ──────────────────

        private async Task HandlePushAsync(JsonElement root)
        {
            if (!_rag.Enabled) return;
            var repo = await FindRepoAsync(root);
            if (repo is null || !repo.UseRag) return;

            if (!root.TryGetProperty("push", out var push) || !push.TryGetProperty("changes", out var changes)) return;

            foreach (var c in changes.EnumerateArray())
            {
                var type = BitbucketJson.Str(c, "new", "type");
                var name = BitbucketJson.Str(c, "new", "name");
                if (type == "branch" && name == repo.DefaultBranch)
                {
                    var id = repo.Id;
                    BackgroundJob.Enqueue<IIndexRepoJob>(j => j.ExecuteAsync(id, false));
                    _log.LogInformation("Bitbucket push to {Branch} -> incremental index enqueued for repo {Id}", name, id);
                    return;
                }
            }
        }
    }

}
