using Microsoft.Extensions.Options;
using Models.DTOs;
using Repository.Rag;
using Services.Archieve;
using Services.BitbucketApiClient;
using Services.BitbucketConnectService;
using Services.BitbucketTokenProvider;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;

namespace Services.RepoSource
{
    public class BitbucketRepoSource : IRepoSource
    {
        private readonly IHttpClientFactory _http;
        private readonly IBitbucketApiClient _api;
        private readonly IBitbucketTokenProvider _tokens;
        private readonly BitbucketOptions _opt;

        public BitbucketRepoSource(IHttpClientFactory http, IBitbucketApiClient api, IBitbucketTokenProvider tokens,
            IOptions<BitbucketOptions> opt)
        {
            _http = http; _api = api; _tokens = tokens; _opt = opt.Value;
        }

        public string Provider => ProviderIds.Bitbucket;

        public async Task<string> GetHeadShaAsync(IndexTarget t, CancellationToken ct)
        {
            var token = await _tokens.GetAccessTokenAsync(1, ct);
            return await _api.ResolveCommitHashAsync(token, t.FullName, t.DefaultBranch, ct)
                   ?? throw new InvalidOperationException($"Bitbucket: branch '{t.DefaultBranch}' not found in {t.FullName}");
        }

        // https://bitbucket.org/{workspace}/{repo}/get/{commit}.tar.gz  (works with an OAuth access token)
        public async Task<ArchiveHandle> OpenArchiveAsync(IndexTarget t, string sha, CancellationToken ct)
        {
            var token = await _tokens.GetAccessTokenAsync(1, ct);

            var client = _http.CreateClient();
            client.Timeout = Timeout.InfiniteTimeSpan;

            using var req = new HttpRequestMessage(HttpMethod.Get, $"{_opt.SiteUrl.TrimEnd('/')}/{t.FullName}/get/{sha}.tar.gz");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var code = (int)resp.StatusCode;
                resp.Dispose();
                throw new InvalidOperationException($"Bitbucket archive download failed {code}");
            }
            return new ArchiveHandle(resp, await resp.Content.ReadAsStreamAsync(ct));
        }
    }
}
