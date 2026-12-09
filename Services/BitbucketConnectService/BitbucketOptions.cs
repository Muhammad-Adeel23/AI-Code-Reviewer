using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Services.BitbucketConnectService
{
    public class BitbucketOptions
    {
        public string ClientId { get; set; } = "";           // OAuth consumer key
        public string ClientSecret { get; set; } = "";       // OAuth consumer secret
        public string WebhookSecret { get; set; } = "";      // any long random string; used to sign/verify webhooks (X-Hub-Signature)
        public string ApiBaseUrl { get; set; } = "https://api.bitbucket.org/2.0";
        public string SiteUrl { get; set; } = "https://bitbucket.org";
        public int MaxInlineComments { get; set; } = 15;     // Bitbucket has no batched review: 1 API call per inline comment
    }

}
