using Microsoft.EntityFrameworkCore;
using Models.Entities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Repository.GitConnection
{
    public class GitConnectionRepository : IGitConnectionRepository
    {
        private readonly AppDbContext _db;
        public GitConnectionRepository(AppDbContext db) => _db = db;

        private static string StateProvider(string provider) => provider + "Connect";   // same convention as "GitHubConnect"

        public async Task<string> SaveOAuthStateAsync(int userId, string provider)
        {
            var state = Guid.NewGuid().ToString("N");
            _db.OauthStates.Add(new OauthState
            {
                State = state,
                Provider = StateProvider(provider),
                UserId = userId,
                ExpiresAt = DateTime.UtcNow.AddMinutes(10),
                IsUsed = false,
                CreatedAt = DateTime.UtcNow
            });
            await _db.SaveChangesAsync();
            return state;
        }

        public async Task<int?> ValidateAndConsumeStateAsync(string state, string provider)
        {
            var p = StateProvider(provider);
            var row = await _db.OauthStates.FirstOrDefaultAsync(s =>
                s.State == state && s.Provider == p && !s.IsUsed && s.ExpiresAt > DateTime.UtcNow);
            if (row is null) return null;

            row.IsUsed = true;                       // one-time use
            await _db.SaveChangesAsync();
            return row.UserId;
        }

        public Task<Models.Entities.GitConnection?> GetAsync(int userId, string provider) =>
            _db.GitConnections.FirstOrDefaultAsync(g => g.UserId == userId && g.Provider == provider);

        public Task<bool> IsLinkedToAnotherUserAsync(string provider, string externalUserId, int userId) =>
            _db.GitConnections.AnyAsync(g => g.Provider == provider && g.ExternalUserId == externalUserId && g.UserId != userId);

        public async Task UpsertAsync(Models.Entities.GitConnection c)
        {
            var existing = await _db.GitConnections.FirstOrDefaultAsync(g => g.UserId == c.UserId && g.Provider == c.Provider);
            if (existing is null)
            {
                c.CreatedAt = DateTime.UtcNow;
                c.UpdatedAt = DateTime.UtcNow;
                _db.GitConnections.Add(c);
            }
            else
            {
                existing.ExternalUserId = c.ExternalUserId;
                existing.Login = c.Login;
                existing.DisplayName = c.DisplayName;
                existing.AvatarUrl = c.AvatarUrl;
                existing.AccessToken = c.AccessToken;
                existing.RefreshToken = c.RefreshToken;
                existing.ExpiresAt = c.ExpiresAt;
                existing.Scopes = c.Scopes;
                existing.UpdatedAt = DateTime.UtcNow;
            }
            await _db.SaveChangesAsync();
        }

        public async Task UpdateTokensAsync(int userId, string provider, string accessToken, string? refreshToken, DateTime? expiresAt)
        {
            var c = await _db.GitConnections.FirstOrDefaultAsync(g => g.UserId == userId && g.Provider == provider)
                    ?? throw new KeyNotFoundException("Connection nahi mili");
            c.AccessToken = accessToken;
            if (!string.IsNullOrEmpty(refreshToken)) c.RefreshToken = refreshToken;
            c.ExpiresAt = expiresAt;
            c.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
        }

        public async Task DeleteAsync(int userId, string provider)
        {
            var c = await _db.GitConnections.FirstOrDefaultAsync(g => g.UserId == userId && g.Provider == provider);
            if (c is null) return;
            _db.GitConnections.Remove(c);
            await _db.SaveChangesAsync();
        }

        public Task<int?> FindOrgMemberAsync(string provider, string externalUserId, int organizationId) =>
            _db.GitConnections
                .Where(g => g.Provider == provider && g.ExternalUserId == externalUserId
                            && _db.OrganizationMembers.Any(m => m.UserId == g.UserId
                                                                && m.OrganizationId == organizationId
                                                                && m.Status == "Active"))
                .Select(g => (int?)g.UserId)
                .FirstOrDefaultAsync();
    }

}
