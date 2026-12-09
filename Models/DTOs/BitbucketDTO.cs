using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Models.DTOs
{
    public class BitbucketConnectUrlResponse
    {
        public string Url { get; set; } = string.Empty;
        public string State { get; set; } = string.Empty;
    }

    public class BitbucketConnectResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public string Login { get; set; } = string.Empty;
        public string RedirectUrl { get; set; } = string.Empty;
    }

    public class BitbucketConnectionStatus
    {
        public bool IsConnected { get; set; }
        public string? Login { get; set; }
        public string? DisplayName { get; set; }
        public string? AvatarUrl { get; set; }
    }

    public class BitbucketRepoDto
    {
        public string Uuid { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;      // "workspace/repo-slug"
        public string? Description { get; set; }
        public string? Language { get; set; }
        public bool IsPrivate { get; set; }
        public string DefaultBranch { get; set; } = "main";
        public string HtmlUrl { get; set; } = string.Empty;
        public bool AlreadyImported { get; set; }
    }

    public class BitbucketImportRequest
    {
        public string Uuid { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;
        public string? Language { get; set; }
        public string DefaultBranch { get; set; } = "main";
        public bool IsPrivate { get; set; }
        public string? HtmlUrl { get; set; }
    }
}
