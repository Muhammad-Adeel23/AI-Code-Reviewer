    using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using static Models.DTOs.GitHubDTO;

namespace Services.BitbucketRepositoryService
{
    public interface IBitbucketRepositoryService
    {
        Task<List<Models.DTOs.BitbucketRepoDto>> GetAvailableRepositoriesAsync(int userId);
        Task<ImportRepositoryResponse> ImportRepositoryAsync(int userId, int organizationId, Models.DTOs.BitbucketImportRequest request);
        Task<int> SyncOpenPullRequestsAsync(int userId, int organizationId, int repositoryId);
    }
}
