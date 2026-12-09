using Models.DTOs;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Services.Bitbucket
{
    public record BbTokenResponse(string AccessToken, string? RefreshToken, int ExpiresInSeconds, string? Scopes);
    public record BbUser(string Uuid, string Nickname, string DisplayName, string? AvatarUrl);
    public record BbRepo(string Uuid, string Name, string FullName, string? Description, string? Language,
        bool IsPrivate, string DefaultBranch, string HtmlUrl);
    public record BbPullRequest(int Id, string Title, string? Description, string State,
        string AuthorUuid, string AuthorNickname, string? AuthorAvatar,
        string SourceBranch, string SourceHash, string DestinationBranch, string HtmlUrl,
        DateTime CreatedOn, DateTime UpdatedOn);
    public record BbInline(string Path, int To);

    public class BitbucketApiException : Exception
    {
        public int Status { get; }
        public BitbucketApiException(int status, string message) : base(message) => Status = status;
    }

    /// <summary>Null-safe navigation + parsing of Bitbucket JSON (same shape in API responses and webhook payloads).</summary>
    public static class BitbucketJson
    {
        public static JsonElement? Dig(JsonElement e, params string[] path)
        {
            var cur = e;
            foreach (var p in path)
            {
                if (cur.ValueKind != JsonValueKind.Object || !cur.TryGetProperty(p, out cur)) return null;
            }
            return cur.ValueKind == JsonValueKind.Null ? null : cur;
        }

        public static string? Str(JsonElement e, params string[] path)
        {
            var v = Dig(e, path);
            return v is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;
        }

        public static DateTime Date(JsonElement e, string name)
        {
            var s = Str(e, name);
            return s != null && DateTimeOffset.TryParse(s, out var d) ? d.UtcDateTime : DateTime.UtcNow;
        }

        public static BbPullRequest ParsePullRequest(JsonElement pr) => new(
            Id: pr.GetProperty("id").GetInt32(),
            Title: Str(pr, "title") ?? "",
            Description: string.IsNullOrWhiteSpace(Str(pr, "description")) ? null : Str(pr, "description"),
            State: Str(pr, "state") ?? "OPEN",
            AuthorUuid: ProviderIds.NormalizeUuid(Str(pr, "author", "uuid") ?? ""),
            AuthorNickname: Str(pr, "author", "nickname") ?? Str(pr, "author", "display_name") ?? "unknown",
            AuthorAvatar: Str(pr, "author", "links", "avatar", "href"),
            SourceBranch: Str(pr, "source", "branch", "name") ?? "",
            SourceHash: ProviderIds.ShortHash(Str(pr, "source", "commit", "hash")),
            DestinationBranch: Str(pr, "destination", "branch", "name") ?? "",
            HtmlUrl: Str(pr, "links", "html", "href") ?? "",
            CreatedOn: Date(pr, "created_on"),
            UpdatedOn: Date(pr, "updated_on"));

        public static BbRepo ParseRepo(JsonElement r) => new(
            Uuid: ProviderIds.NormalizeUuid(Str(r, "uuid") ?? ""),
            Name: Str(r, "name") ?? "",
            FullName: Str(r, "full_name") ?? "",
            Description: Str(r, "description"),
            Language: string.IsNullOrWhiteSpace(Str(r, "language")) ? null : Str(r, "language"),
            IsPrivate: Dig(r, "is_private") is { ValueKind: JsonValueKind.True },
            DefaultBranch: Str(r, "mainbranch", "name") ?? "main",
            HtmlUrl: Str(r, "links", "html", "href") ?? "");
    }

}
