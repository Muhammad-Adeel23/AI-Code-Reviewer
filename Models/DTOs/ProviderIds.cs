using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace Models.DTOs
{
    public static class ProviderIds
    {
        public const string GitHub = "GitHub";
        public const string Bitbucket = "Bitbucket";

        /// <summary>"{ABC-...}" -> "abc-..." (no braces, lower case).</summary>
        public static string NormalizeUuid(string uuid) => uuid.Trim().Trim('{', '}').ToLowerInvariant();

        public static long RepoKey(string bitbucketUuid)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes("bitbucket:" + NormalizeUuid(bitbucketUuid)));
            var v = BitConverter.ToInt64(hash, 0) & long.MaxValue;     // 63 bit positive
            return -(v == 0 ? 1 : v);
        }

        public static long PullRequestKey(int repositoryId, int number) => -((long)repositoryId * 1_000_000L + number);

        /// <summary>Bitbucket sends 12 or 40 char hashes depending on the endpoint; we always store/compare the first 12.</summary>
        public static string ShortHash(string? hash) =>
            string.IsNullOrEmpty(hash) ? "" : hash.ToLowerInvariant()[..Math.Min(12, hash.Length)];
    }

}
