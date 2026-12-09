using Models.DTOs;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Services.Bitbucket;

namespace Services.BitbucketApiClient
{
    public interface IBitbucketApiClient
    {
        Task<BbTokenResponse> ExchangeCodeAsync(string code, CancellationToken ct = default);
        Task<BbTokenResponse> RefreshAsync(string refreshToken, CancellationToken ct = default);
        Task<BbUser> GetCurrentUserAsync(string token, CancellationToken ct = default);
        Task<List<BbRepo>> ListAdminRepositoriesAsync(string token, CancellationToken ct = default);
        Task<string> CreateWebhookAsync(string token, string fullName, string url, string secret, CancellationToken ct = default);
        Task DeleteWebhookAsync(string token, string fullName, string hookUuid, CancellationToken ct = default);
        Task<BbPullRequest?> GetPullRequestAsync(string token, string fullName, int id, CancellationToken ct = default);
        Task<List<BbPullRequest>> ListOpenPullRequestsAsync(string token, string fullName, CancellationToken ct = default);
        Task<string> GetPullRequestDiffAsync(string token, string fullName, int id, CancellationToken ct = default);
        /// <returns>the new comment id, or null if Bitbucket rejected it (e.g. inline line not part of the diff).</returns>
        Task<long?> PostCommentAsync(string token, string fullName, int prId, string markdown, BbInline? inline, CancellationToken ct = default);
        Task PostBuildStatusAsync(string token, string fullName, string commitHash, string state, string key,
            string name, string url, string description, CancellationToken ct = default);
        Task<string?> ResolveCommitHashAsync(string token, string fullName, string revision, CancellationToken ct = default);
    }
}
