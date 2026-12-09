using Models.DTOs;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Services.BitbucketConnectService
{
    public interface IBitbucketConnectService
    {
        Task<BitbucketConnectUrlResponse> GetConnectUrlAsync(int userId);
        Task<BitbucketConnectResult> HandleCallbackAsync(string code, string state);
        Task<BitbucketConnectionStatus> GetStatusAsync(int userId);
        Task DisconnectAsync(int userId);
    }

}
