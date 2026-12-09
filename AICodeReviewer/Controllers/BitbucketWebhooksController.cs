using Hangfire;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Services.BitbucketWebhookService;
using System.Text;

namespace AICodeReviewer.Controllers
{
    [ApiController]
    [Route("api/webhooks")]
    public class BitbucketWebhooksController : ControllerBase
    {
        private readonly IBitbucketWebhookService _webhooks;
        private readonly IConfiguration _config;
        private readonly ILogger<BitbucketWebhooksController> _logger;

        public BitbucketWebhooksController(IBitbucketWebhookService webhooks, IConfiguration config,
            ILogger<BitbucketWebhooksController> logger)
        {
            _webhooks = webhooks; _config = config; _logger = logger;
        }

        // POST /api/webhooks/bitbucket   (no [Authorize]: Bitbucket calls it; the HMAC signature is the authentication)
        [HttpPost("bitbucket")]
        public async Task<IActionResult> BitbucketWebhook()
        {
            using var reader = new StreamReader(Request.Body, Encoding.UTF8);
            var payload = await reader.ReadToEndAsync();

            var eventKey = Request.Headers["X-Event-Key"].ToString();
            if (string.IsNullOrEmpty(eventKey))
                return BadRequest(new { received = false, message = "X-Event-Key header missing" });

            var secret = _config["Bitbucket:WebhookSecret"];
            if (string.IsNullOrWhiteSpace(secret))
            {
                _logger.LogError("Bitbucket:WebhookSecret is not configured - rejecting webhook");
                return StatusCode(500, new { received = false });
            }

            if (!_webhooks.VerifySignature(payload, Request.Headers["X-Hub-Signature"].ToString(), secret))
            {
                _logger.LogWarning("Invalid Bitbucket webhook signature (event {Event})", eventKey);
                return Unauthorized(new { received = false });
            }

            // process in a Hangfire job: fresh DI scope, retries, visible in the dashboard (never fire-and-forget on the request scope)
            BackgroundJob.Enqueue<IBitbucketWebhookService>(s => s.ProcessEventAsync(eventKey, payload));
            return Ok(new { received = true });
        }
    }
}
