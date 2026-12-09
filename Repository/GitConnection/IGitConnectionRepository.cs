using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
namespace Repository.GitConnection
{
    public interface IGitConnectionRepository
    {
        Task<string> SaveOAuthStateAsync(int userId, string provider);
        Task<int?> ValidateAndConsumeStateAsync(string state, string provider);

        Task<Models.Entities.GitConnection?> GetAsync(int userId, string provider);
        Task<bool> IsLinkedToAnotherUserAsync(string provider, string externalUserId, int userId);
        Task UpsertAsync(Models.Entities.GitConnection connection);
        Task UpdateTokensAsync(int userId, string provider, string accessToken, string? refreshToken, DateTime? expiresAt);
        Task DeleteAsync(int userId, string provider);

        /// <summary>Maps a provider account to one of OUR users who is an active member of the organization.</summary>
        Task<int?> FindOrgMemberAsync(string provider, string externalUserId, int organizationId);
    }
}
