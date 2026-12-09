using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Services.BitbucketWebhookService
{
    public interface IBitbucketWebhookService
    {
        bool VerifySignature(string payload, string? signatureHeader, string secret);
        /// <summary>Runs inside a Hangfire job (fresh DI scope, retries, dashboard) - never on the request thread.</summary>
        Task ProcessEventAsync(string eventKey, string payload);
    }
}
