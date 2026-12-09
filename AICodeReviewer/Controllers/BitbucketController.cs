using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Models.ApiResponseModels;
using Models.DTOs;
using Models.Entities;
using Services.BitbucketConnectService;
using Services.BitbucketRepositoryService;
using System.Security.Claims;
using static Models.DTOs.GitHubDTO;

namespace AICodeReviewer.Controllers
{
    [ApiController]
    [Route("api/bitbucket")]
    [Produces("application/json")]
    public class BitbucketController : BaseController
    {
        private readonly IBitbucketConnectService _connect;
        private readonly AppDbContext _dbcontext;
        private readonly IBitbucketRepositoryService _repos;
        private readonly IConfiguration _config;
        private readonly ILogger<BitbucketController> _logger;

        public BitbucketController(IBitbucketConnectService connect, IBitbucketRepositoryService repos,
            IConfiguration config, ILogger<BitbucketController> logger, AppDbContext _dbcontext)
        {
            _connect = connect; _repos = repos; _config = config; _logger = logger; _dbcontext = _dbcontext;
        }

        private bool IsManager =>
            string.Equals(User.FindFirstValue("orgRole"), "Owner", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(User.FindFirstValue("orgRole"), "Admin", StringComparison.OrdinalIgnoreCase);

        // GET /api/bitbucket/connect  -> { url, state }  (frontend redirects the browser to url)
        [HttpGet("connect")]
        [Authorize]
        public async Task<IActionResult> GetConnectUrl() =>
            Ok(ApiResponse<BitbucketConnectUrlResponse>.Ok(await _connect.GetConnectUrlAsync((int)_userId)));

        // GET /api/bitbucket/connect/callback   (Bitbucket redirects here: no [Authorize], the one-time state identifies the user)
        [HttpGet("connect/callback")]
        public async Task<IActionResult> ConnectCallback([FromQuery] string? code, [FromQuery] string? state, [FromQuery] string? error = null)
        {
            var USerId = await _dbcontext.Users.FindAsync(1);
            var USerIds = await _dbcontext.Users.FindAsync(2);
            var USerIds = await _dbcontext.Users.FindAsync(2);

            var frontend = (_config["App:FrontendUrl"] ?? "http://localhost:8080").TrimEnd('/');

            if (!string.IsNullOrEmpty(error)) return Redirect($"{frontend}/settings?bitbucket=denied");
            if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(state))
                return Redirect($"{frontend}/settings?bitbucket=error&msg=missing_params");

            try
            {
                var result = await _connect.HandleCallbackAsync(code, state);
                return Redirect(result.RedirectUrl);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning("Bitbucket callback unauthorized: {Msg}", ex.Message);
                return Redirect($"{frontend}/settings?bitbucket=error&msg=invalid_state");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Bitbucket callback error");
                return Redirect($"{frontend}/settings?bitbucket=error&msg={Uri.EscapeDataString(ex.Message)}");
            }
        }

        // GET /api/bitbucket/connection-status
        [HttpGet("connection-status")]
        [Authorize]
        public async Task<IActionResult> GetConnectionStatus() =>
            Ok(ApiResponse<BitbucketConnectionStatus>.Ok(await _connect.GetStatusAsync((int)_userId)));

        // DELETE /api/bitbucket/disconnect
        [HttpDelete("disconnect")]
        [Authorize]
        public async Task<IActionResult> Disconnect()
        {
            await _connect.DisconnectAsync((int)_userId);
            return Ok(ApiResponse.OkNoData("Bitbucket disconnect ho gaya"));
        }

        // GET /api/bitbucket/repositories   (repositories where the user is admin = webhook can be created)
        [HttpGet("repositories")]
        [Authorize]
        public async Task<IActionResult> GetRepositories() =>
            Ok(ApiResponse<List<BitbucketRepoDto>>.Ok(await _repos.GetAvailableRepositoriesAsync((int)_userId)));

        // POST /api/bitbucket/repositories/import   (Owner / Admin)
        [HttpPost("repositories/import")]
        [Authorize]
        public async Task<IActionResult> Import([FromBody] BitbucketImportRequest request)
        {
            if (!IsManager) return StatusCode(403, ApiResponse<object>.Fail("Sirf Owner/Admin repository import kar sakta hai"));

            var result = await _repos.ImportRepositoryAsync((int)_userId, (int)_OrganizationId, request);
            return StatusCode(201, ApiResponse<ImportRepositoryResponse>.Ok(result, result.Message));
        }

        // POST /api/bitbucket/repositories/{id}/sync   (Owner / Admin) - re-reads open PRs + diffs (use if a webhook was missed)
        [HttpPost("repositories/{id:int}/sync")]
        [Authorize]
        public async Task<IActionResult> Sync(int id)
        {
            if (!IsManager) return StatusCode(403, ApiResponse<object>.Fail("Sirf Owner/Admin sync kar sakta hai"));

            var n = await _repos.SyncOpenPullRequestsAsync((int)_userId, (int)_OrganizationId, id);
            return Ok(ApiResponse<object>.Ok(new { prsSynced = n }, $"{n} PRs synced"));
        }
    }
}
