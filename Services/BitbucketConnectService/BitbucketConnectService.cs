using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Models.DTOs;
using Models.Entities;
using Repository.GitConnection;
using Services.BitbucketApiClient;
using Services.TokenProtector;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Services.BitbucketConnectService
{
    public class BitbucketConnectService : IBitbucketConnectService
    {
        private readonly IGitConnectionRepository _connections;
        private readonly IBitbucketApiClient _api;
        private readonly ITokenProtector _protector;
        private readonly BitbucketOptions _opt;
        private readonly ILogger<BitbucketConnectService> _log;
        private readonly string _frontendUrl;

        public BitbucketConnectService(IGitConnectionRepository connections, IBitbucketApiClient api, ITokenProtector protector,
            IOptions<BitbucketOptions> opt, IConfiguration config, ILogger<BitbucketConnectService> log)
        {
            _connections = connections; _api = api; _protector = protector; _opt = opt.Value; _log = log;
            _frontendUrl = (config["App:FrontendUrl"] ?? "http://localhost:8080").TrimEnd('/');
        }

        public async Task<BitbucketConnectUrlResponse> GetConnectUrlAsync(int userId)
        {
            if (string.IsNullOrWhiteSpace(_opt.ClientId))
                throw new InvalidOperationException("Bitbucket:ClientId configure nahi hai");

            var state = await _connections.SaveOAuthStateAsync(userId, ProviderIds.Bitbucket);

            // The callback URL and the scopes are configured on the OAuth consumer in Bitbucket, not sent per request.
            var url = $"{_opt.SiteUrl.TrimEnd('/')}/site/oauth2/authorize" +
                      $"?client_id={Uri.EscapeDataString(_opt.ClientId)}&response_type=code&state={state}";

            return new BitbucketConnectUrlResponse { Url = url, State = state };
        }

        public async Task<BitbucketConnectResult> HandleCallbackAsync(string code, string state)
        {
            var userId = await _connections.ValidateAndConsumeStateAsync(state, ProviderIds.Bitbucket)
                         ?? throw new UnauthorizedAccessException("Invalid ya expired state - dobara try karein");

            var token = await _api.ExchangeCodeAsync(code);
            var bbUser = await _api.GetCurrentUserAsync(token.AccessToken);

            if (await _connections.IsLinkedToAnotherUserAsync(ProviderIds.Bitbucket, bbUser.Uuid, userId))
                throw new InvalidOperationException("Yeh Bitbucket account kisi doosre account se already connected hai");

            await _connections.UpsertAsync(new GitConnection
            {
                UserId = userId,
                Provider = ProviderIds.Bitbucket,
                ExternalUserId = bbUser.Uuid,
                Login = bbUser.Nickname,
                DisplayName = bbUser.DisplayName,
                AvatarUrl = bbUser.AvatarUrl,
                AccessToken = _protector.Protect(token.AccessToken),
                RefreshToken = token.RefreshToken is null ? null : _protector.Protect(token.RefreshToken),
                ExpiresAt = DateTime.UtcNow.AddSeconds(token.ExpiresInSeconds),
                Scopes = token.Scopes
            });

            _log.LogInformation("Bitbucket connected - UserId {Id} -> {Login}", userId, bbUser.Nickname);

            return new BitbucketConnectResult
            {
                Success = true,
                Message = $"Bitbucket '{bbUser.Nickname}' connect ho gaya",
                Login = bbUser.Nickname,
                RedirectUrl = $"{_frontendUrl}/settings?bitbucket=connected"
            };
        }

        public async Task<BitbucketConnectionStatus> GetStatusAsync(int userId)
        {
            var c = await _connections.GetAsync(userId, ProviderIds.Bitbucket);
            return c is null
                ? new BitbucketConnectionStatus { IsConnected = false }
                : new BitbucketConnectionStatus { IsConnected = true, Login = c.Login, DisplayName = c.DisplayName, AvatarUrl = c.AvatarUrl };
        }

        public Task DisconnectAsync(int userId) => _connections.DeleteAsync(userId, ProviderIds.Bitbucket);
    }

}
