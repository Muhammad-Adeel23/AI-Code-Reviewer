using Microsoft.Extensions.Logging;
using Models.DTOs;
using Repository.GitConnection;
using Services.BitbucketApiClient;
using Services.TokenProtector;
using System;
using System.Collections.Concurrent;
using Services.Bitbucket;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Services.BitbucketTokenProvider
{
    public class BitbucketTokenProvider : IBitbucketTokenProvider
    {
        private static readonly ConcurrentDictionary<int, SemaphoreSlim> Locks = new();

        private readonly IGitConnectionRepository _connections;
        private readonly IBitbucketApiClient _api;
        private readonly ITokenProtector _protector;
        private readonly ILogger<BitbucketTokenProvider> _log;

        public BitbucketTokenProvider(IGitConnectionRepository connections, IBitbucketApiClient api,
            ITokenProtector protector, ILogger<BitbucketTokenProvider> log)
        {
            _connections = connections; _api = api; _protector = protector; _log = log;
        }

        public async Task<string> GetAccessTokenAsync(int userId, CancellationToken ct = default)
        {
            var conn = await _connections.GetAsync(userId, ProviderIds.Bitbucket)
                       ?? throw new InvalidOperationException("Bitbucket connect nahi hai - Bitbucket dobara connect karein");

            if (IsFresh(conn.ExpiresAt)) return _protector.Unprotect(conn.AccessToken)!;

            var gate = Locks.GetOrAdd(userId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(ct);
            try
            {
                // another job may have refreshed while we waited
                conn = await _connections.GetAsync(userId, ProviderIds.Bitbucket)
                       ?? throw new InvalidOperationException("Bitbucket connect nahi hai");
                if (IsFresh(conn.ExpiresAt)) return _protector.Unprotect(conn.AccessToken)!;

                var refresh = _protector.Unprotect(conn.RefreshToken);
                if (string.IsNullOrEmpty(refresh))
                    throw new InvalidOperationException("Bitbucket token expire ho gaya - dobara connect karein");

                try
                {
                    var fresh = await _api.RefreshAsync(refresh, ct);
                    await _connections.UpdateTokensAsync(userId, ProviderIds.Bitbucket,
                        _protector.Protect(fresh.AccessToken),
                        fresh.RefreshToken is null ? null : _protector.Protect(fresh.RefreshToken),
                        DateTime.UtcNow.AddSeconds(fresh.ExpiresInSeconds));

                    _log.LogInformation("Bitbucket token refreshed for user {UserId}", userId);
                    return fresh.AccessToken;
                }
                catch (BitbucketApiException ex)
                {
                    _log.LogError(ex, "Bitbucket token refresh failed for user {UserId}", userId);
                    throw new InvalidOperationException("Bitbucket token refresh fail hua - Bitbucket dobara connect karein");
                }
            }
            finally { gate.Release(); }
        }

        private static bool IsFresh(DateTime? expiresAt) => expiresAt is null || expiresAt > DateTime.UtcNow.AddMinutes(2);
    }

}
