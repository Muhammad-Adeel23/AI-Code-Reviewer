using Models.Entities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Repository.BitBucket
{
    public record BbRepoRef(int Id, int OwnerUserId, int? OrganizationId, string FullName, string DefaultBranch,
    bool AutoReview, bool UseRag, bool IsActive);

    public record BbPrUpsert(
        int RepositoryId, int Number, string Title, string? Description,
        string AuthorLogin, string? AuthorAvatar, int? AuthorUserId,
        string SourceBranch, string TargetBranch, string Url,
        string HeadSha, DateTime CreatedOn, DateTime UpdatedOn);

    public record BbPrUpsertResult(int PrId, bool IsNew, bool HeadChanged);

    /// <summary>All database access for Bitbucket repositories and pull requests.</summary>
    public interface IBitbucketRepoRepository
    {
        Task<BbRepoRef?> FindByExternalIdAsync(string externalRepoId);
        Task<BbRepoRef?> GetAsync(int repositoryId, int organizationId);
        Task<HashSet<string>> GetImportedExternalIdsAsync();

        Task<int> AddRepositoryAsync(Models.Entities.Repository repo);
        Task SetWebhookAsync(int repositoryId, string? hookUuid, bool active);
        Task TouchSyncedAsync(int repositoryId);

        Task<BbPrUpsertResult> UpsertPullRequestAsync(BbPrUpsert data);
        Task ReplaceFilesAsync(int pullRequestId, IReadOnlyList<PullRequestFile> files);
        Task SetStatusAsync(int repositoryId, int number, string status, DateTime? mergedAt);
        Task SetReviewStateAsync(int pullRequestId, string reviewStatus, bool clearMergeRecommendation);
    }

}
