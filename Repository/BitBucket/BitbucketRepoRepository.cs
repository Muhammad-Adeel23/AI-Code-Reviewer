using Microsoft.EntityFrameworkCore;
using Models.DTOs;
using Models.Entities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Repository.BitBucket
{
    public class BitbucketRepoRepository : IBitbucketRepoRepository
    {
        private readonly AppDbContext _db;
        public BitbucketRepoRepository(AppDbContext db) => _db = db;

        private static BbRepoRef ToRef(Models.Entities.Repository r) =>
            new(r.Id, r.OwnerId, r.OrganizationId, r.FullName, r.DefaultBranch, r.AutoReview, r.UseRag, r.IsActive);

        public async Task<BbRepoRef?> FindByExternalIdAsync(string externalRepoId)
        {
            var r = await _db.Repositories.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Provider == ProviderIds.Bitbucket && x.ExternalRepoId == externalRepoId);
            return r is null ? null : ToRef(r);
        }

        public async Task<BbRepoRef?> GetAsync(int repositoryId, int organizationId)
        {
            var r = await _db.Repositories.AsNoTracking().FirstOrDefaultAsync(x =>
                x.Id == repositoryId && x.Provider == ProviderIds.Bitbucket && x.OrganizationId == organizationId && x.IsActive);
            return r is null ? null : ToRef(r);
        }

        public async Task<HashSet<string>> GetImportedExternalIdsAsync() =>
            (await _db.Repositories.AsNoTracking()
                .Where(r => r.Provider == ProviderIds.Bitbucket && r.ExternalRepoId != null)
                .Select(r => r.ExternalRepoId!)
                .ToListAsync()).ToHashSet();

        public async Task<int> AddRepositoryAsync(Models.Entities.Repository repo)
        {
            _db.Repositories.Add(repo);
            await _db.SaveChangesAsync();
            return repo.Id;
        }

        public async Task SetWebhookAsync(int repositoryId, string? hookUuid, bool active)
        {
            var r = await _db.Repositories.FirstAsync(x => x.Id == repositoryId);
            r.ProviderWebhookId = hookUuid;
            r.WebhookActive = active;
            r.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
        }

        public async Task TouchSyncedAsync(int repositoryId)
        {
            var r = await _db.Repositories.FirstAsync(x => x.Id == repositoryId);
            r.LastSyncedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
        }

        public async Task<BbPrUpsertResult> UpsertPullRequestAsync(BbPrUpsert d)
        {
            var pr = await _db.PullRequests.FirstOrDefaultAsync(p => p.RepositoryId == d.RepositoryId && p.Number == d.Number);
            var isNew = pr is null;
            var headChanged = isNew;

            if (pr is null)
            {
                pr = new Models.Entities.PullRequest
                {
                    RepositoryId = d.RepositoryId,
                    Number = d.Number,
                    GitHubPrId = ProviderIds.PullRequestKey(d.RepositoryId, d.Number),   // synthetic, see ProviderIds
                    Status = "Open",
                    ReviewStatus = "Pending",
                    CurrentReviewVersion = 0,
                    GitHubCreatedAt = d.CreatedOn,
                    CreatedAt = DateTime.UtcNow
                };
                _db.PullRequests.Add(pr);
            }
            else
            {
                headChanged = !string.Equals(pr.HeadSha, d.HeadSha, StringComparison.OrdinalIgnoreCase);
            }

            pr.Title = d.Title;
            pr.Description = d.Description;
            pr.AuthorGitHubLogin = d.AuthorLogin;                 // column name is legacy; holds the Bitbucket nickname
            pr.AuthorAvatarUrl = d.AuthorAvatar;
            pr.AuthorUserId ??= d.AuthorUserId;
            pr.SourceBranch = d.SourceBranch;
            pr.TargetBranch = d.TargetBranch;
            pr.GitHubPrUrl = d.Url;                               // column name is legacy; holds the Bitbucket PR url
            pr.Status = "Open";
            pr.GitHubUpdatedAt = d.UpdatedOn;
            pr.UpdatedAt = DateTime.UtcNow;

            if (headChanged)
            {
                pr.HeadSha = d.HeadSha;
                pr.ReviewStatus = "Pending";
                pr.MergeRecommendation = null;                    // old verdict must never be shown for a new commit
            }

            await _db.SaveChangesAsync();
            return new BbPrUpsertResult(pr.Id, isNew, headChanged);
        }

        public async Task ReplaceFilesAsync(int pullRequestId, IReadOnlyList<PullRequestFile> files)
        {
            var old = await _db.PullRequestFiles.Where(f => f.PullRequestId == pullRequestId).ToListAsync();
            _db.PullRequestFiles.RemoveRange(old);

            foreach (var f in files)
            {
                f.PullRequestId = pullRequestId;
                _db.PullRequestFiles.Add(f);
            }

            var pr = await _db.PullRequests.FirstAsync(p => p.Id == pullRequestId);
            pr.TotalAdditions = files.Sum(f => f.Additions);
            pr.TotalDeletions = files.Sum(f => f.Deletions);
            pr.ChangedFilesCount = files.Count;
            pr.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
        }

        public async Task SetStatusAsync(int repositoryId, int number, string status, DateTime? mergedAt)
        {
            var pr = await _db.PullRequests.FirstOrDefaultAsync(p => p.RepositoryId == repositoryId && p.Number == number);
            if (pr is null) return;
            pr.Status = status;
            if (mergedAt.HasValue) pr.MergedAt = mergedAt;
            pr.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
        }

        public async Task SetReviewStateAsync(int pullRequestId, string reviewStatus, bool clearMergeRecommendation)
        {
            var pr = await _db.PullRequests.FirstAsync(p => p.Id == pullRequestId);
            pr.ReviewStatus = reviewStatus;
            if (clearMergeRecommendation) pr.MergeRecommendation = null;
            pr.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
        }
    }
}
