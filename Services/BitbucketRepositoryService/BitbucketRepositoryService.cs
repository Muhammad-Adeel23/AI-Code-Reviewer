using Hangfire;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Models.DTOs;
using Models.Entities;
using Repository.BitBucket;
using Repository.GitConnection;
using Services.Bitbucket;
using Services.BitbucketApiClient;
using Services.BitbucketConnectService;
using Services.BitbucketTokenProvider;
using Services.Rag;
using Services.TokenProtector;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using static Models.DTOs.GitHubDTO;

namespace Services.BitbucketRepositoryService
{
    public class BitbucketRepositoryService : IBitbucketRepositoryService
    {
        private readonly IBitbucketApiClient _api;
        private readonly IBitbucketTokenProvider _tokens;
        private readonly IBitbucketRepoRepository _repos;
        private readonly IGitConnectionRepository _connections;
        private readonly BitbucketOptions _opt;
        private readonly RagOptions _rag;
        private readonly ILogger<BitbucketRepositoryService> _log;
        private readonly string _backendUrl;

        public BitbucketRepositoryService(IBitbucketApiClient api, IBitbucketTokenProvider tokens, IBitbucketRepoRepository repos,
            IGitConnectionRepository connections, IOptions<BitbucketOptions> opt, IOptions<RagOptions> rag,
            IConfiguration config, ILogger<BitbucketRepositoryService> log)
        {
            _api = api; _tokens = tokens; _repos = repos; _connections = connections;
            _opt = opt.Value; _rag = rag.Value; _log = log;
            _backendUrl = (config["App:BackendUrl"] ?? "https://localhost:7260").TrimEnd('/');
        }

        public async Task<List<BitbucketRepoDto>> GetAvailableRepositoriesAsync(int userId)
        {
            var token = await _tokens.GetAccessTokenAsync(userId);
            var repos = await _api.ListAdminRepositoriesAsync(token);
            var imported = await _repos.GetImportedExternalIdsAsync();

            return repos.Select(r => new BitbucketRepoDto
            {
                Uuid = r.Uuid,
                Name = r.Name,
                FullName = r.FullName,
                Description = r.Description,
                Language = r.Language,
                IsPrivate = r.IsPrivate,
                DefaultBranch = r.DefaultBranch,
                HtmlUrl = r.HtmlUrl,
                AlreadyImported = imported.Contains(r.Uuid)
            }).ToList();
        }

        public async Task<ImportRepositoryResponse> ImportRepositoryAsync(int userId, int organizationId, BitbucketImportRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Uuid) || string.IsNullOrWhiteSpace(request.FullName))
                throw new ArgumentException("Uuid aur FullName zaroori hain");

            var uuid = ProviderIds.NormalizeUuid(request.Uuid);
            if ((await _repos.GetImportedExternalIdsAsync()).Contains(uuid))
                throw new InvalidOperationException("Repository has already imported");

            var token = await _tokens.GetAccessTokenAsync(userId);

            var repoId = await _repos.AddRepositoryAsync(new Models.Entities.Repository
            {
                OwnerId = userId,
                OrganizationId = organizationId,
                Provider = ProviderIds.Bitbucket,
                ExternalRepoId = uuid,
                GitHubRepoId = ProviderIds.RepoKey(uuid),            // synthetic negative key, see ProviderIds
                Name = request.Name,
                FullName = request.FullName,
                Language = request.Language,
                DefaultBranch = string.IsNullOrWhiteSpace(request.DefaultBranch) ? "main" : request.DefaultBranch,
                IsPrivate = request.IsPrivate,
                GitHubUrl = request.HtmlUrl,
                IsActive = true,
                WebhookActive = false,
                AutoReview = true,
                UseRag = true,
                SeverityThreshold = "ALL",
                MaxFilesPerReview = 20,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });

            // webhook (needs admin permission on the repository)
            var webhookOk = false;
            try
            {
                var hook = await _api.CreateWebhookAsync(token, request.FullName, $"{_backendUrl}/api/webhooks/bitbucket", _opt.WebhookSecret);
                await _repos.SetWebhookAsync(repoId, hook, true);
                webhookOk = true;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Bitbucket webhook registration failed for {Repo}", request.FullName);
            }

            // existing open PRs (rows + diffs; no review is started, same as the GitHub import)
            var synced = await SyncAsync(token, repoId, request.FullName, organizationId);
            await _repos.TouchSyncedAsync(repoId);

            // vector index for RAG
            if (_rag.Enabled)
                BackgroundJob.Enqueue<IIndexRepoJob>(j => j.ExecuteAsync(repoId, false));

            _log.LogInformation("Bitbucket repo imported: {Repo} webhook={Wh} prs={Prs}", request.FullName, webhookOk, synced);

            return new ImportRepositoryResponse
            {
                Id = repoId,
                Name = request.Name,
                FullName = request.FullName,
                WebhookRegistered = webhookOk,
                PrsSynced = synced,
                Message = $"Repository imported. {synced} PRs synced." + (webhookOk ? "" : " Webhook register nahi hua (repo admin permission check karein).")
            };
        }

        public async Task<int> SyncOpenPullRequestsAsync(int userId, int organizationId, int repositoryId)
        {
            var repo = await _repos.GetAsync(repositoryId, organizationId)
                       ?? throw new KeyNotFoundException("Repository nahi mili");

            var token = await _tokens.GetAccessTokenAsync(repo.OwnerUserId);
            var n = await SyncAsync(token, repo.Id, repo.FullName, organizationId);
            await _repos.TouchSyncedAsync(repo.Id);
            return n;
        }

        private async Task<int> SyncAsync(string token, int repoId, string fullName, int organizationId)
        {
            var count = 0;
            List<BbPullRequest> prs;
            try { prs = await _api.ListOpenPullRequestsAsync(token, fullName); }
            catch (Exception ex)
            {
                _log.LogError(ex, "Could not list open PRs of {Repo}", fullName);
                return 0;
            }

            foreach (var pr in prs)
            {
                try
                {
                    var authorUserId = await _connections.FindOrgMemberAsync(ProviderIds.Bitbucket, pr.AuthorUuid, organizationId);
                    var up = await _repos.UpsertPullRequestAsync(new BbPrUpsert(
                        repoId, pr.Id, pr.Title, pr.Description, pr.AuthorNickname, pr.AuthorAvatar, authorUserId,
                        pr.SourceBranch, pr.DestinationBranch, pr.HtmlUrl, pr.SourceHash, pr.CreatedOn, pr.UpdatedOn));

                    if (!up.HeadChanged && !up.IsNew) { count++; continue; }

                    var files = ToFiles(await _api.GetPullRequestDiffAsync(token, fullName, pr.Id));
                    await _repos.ReplaceFilesAsync(up.PrId, files);
                    count++;
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "Sync failed for {Repo} PR #{Num}", fullName, pr.Id);
                }
            }
            return count;
        }

        internal static List<PullRequestFile> ToFiles(string diff) =>
            UnifiedDiffParser.Parse(diff).Select(f => new PullRequestFile
            {
                FileName = f.Path,
                Status = f.Status,
                Additions = f.Additions,
                Deletions = f.Deletions,
                Patch = f.Patch
            }).ToList();
    }

}
