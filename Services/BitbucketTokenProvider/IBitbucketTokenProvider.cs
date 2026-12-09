using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Services.BitbucketTokenProvider
{
    public interface IBitbucketTokenProvider
    {
        /// <summary>A valid access token for this user. Refreshes it first if it expires within 2 minutes.</summary>
        Task<string> GetAccessTokenAsync(int userId, CancellationToken ct = default);
    }
}
