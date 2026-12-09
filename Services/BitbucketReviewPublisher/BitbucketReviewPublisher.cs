using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Models.DTOs;
using Models.Entities;
using Repository.ReviewExecutionRepository;
using Services.AIReview;
using Services.Bitbucket;
using Services.BitbucketApiClient;
using Services.BitbucketConnectService;
using Services.BitbucketTokenProvider;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Services.BitbucketReviewPublisher
{
    public class BitbucketReviewPublisher : IReviewpublisher
    {
        private readonly IBitbucketApiClient _api;
        private readonly IBitbucketTokenProvider _tokens;
        private readonly IReviewExecutionRepository _exec;
        private readonly BitbucketOptions _opt;
        private readonly ILogger<BitbucketReviewPublisher> _log;
        private readonly bool _postStatus;

        public BitbucketReviewPublisher(IBitbucketApiClient api, IBitbucketTokenProvider tokens, IReviewExecutionRepository exec,
            IOptions<BitbucketOptions> opt, IConfiguration cfg, ILogger<BitbucketReviewPublisher> log)
        {
            _api = api; _tokens = tokens; _exec = exec; _opt = opt.Value; _log = log;
            _postStatus = cfg.GetValue("Review:PostCommitStatus", true);
        }

        public string Provider => ProviderIds.Bitbucket;

        public async Task PostAsync(Models.Entities.PullRequest pr, Review review, IReadOnlyList<ReviewIssue> issues,
            IReadOnlyDictionary<int, string>? ruleTitles, CancellationToken ct = default)
        {
            if (review.GitHubReviewId != null) return;                         // already posted (job retry)

            var repo = pr.Repository;
            var token = await _tokens.GetAccessTokenAsync(repo.OwnerId, ct);

            var already = await _exec.GetPostedFingerprintsAsync(pr.Id, review.Id, ct);
            var commentable = pr.PullRequestFiles
                .GroupBy(f => f.FileName)
                .ToDictionary(g => g.Key, g => DiffAnnotator.CommentableLines(g.First().Patch), StringComparer.Ordinal);

            // choose what becomes an inline comment
            var inline = new List<ReviewIssue>();
            var rest = new List<ReviewIssue>();
            var repeated = 0;
            foreach (var issue in issues.OrderBy(i => Rank(i.Severity)))
            {
                if (issue.Fingerprint != null && already.Contains(issue.Fingerprint)) { repeated++; continue; }

                var ok = inline.Count < _opt.MaxInlineComments
                         && issue.FileName != null && issue.LineNumber != null
                         && commentable.TryGetValue(issue.FileName, out var lines)
                         && lines.Contains(issue.LineNumber.Value);
                (ok ? inline : rest).Add(issue);
            }

            // inline comments, one request each; a rejected one falls back into the summary
            var postedInline = new List<ReviewIssue>();
            foreach (var issue in inline)
            {
                var id = await _api.PostCommentAsync(token, repo.FullName, pr.Number,
                    CommentBody(issue, review.Version, RuleTitle(issue, ruleTitles)),
                    new BbInline(issue.FileName!, issue.LineNumber!.Value), ct);

                if (id != null) postedInline.Add(issue); else rest.Add(issue);
            }

            // summary comment
            var summaryId = await _api.PostCommentAsync(token, repo.FullName, pr.Number,
                SummaryBody(review, rest, repeated, postedInline.Count), null, ct);

            if (summaryId != null)
                await _exec.MarkPostedToGitHubAsync(review.Id, summaryId.Value, postedInline.Select(i => i.Id).ToList(), ct);
            else
                _log.LogWarning("Bitbucket PR #{Num}: summary comment was not accepted", pr.Number);

            if (_postStatus) await PostStatusAsync(pr, review, token, ct);

            _log.LogInformation("Posted review to Bitbucket PR #{Num}: {I} inline, {R} in summary", pr.Number, postedInline.Count, rest.Count);
        }

        private async Task PostStatusAsync(Models.Entities.PullRequest pr, Review review, string token, CancellationToken ct)
        {
            try
            {
                var hash = await _api.ResolveCommitHashAsync(token, pr.Repository.FullName, pr.HeadSha ?? "", ct) ?? pr.HeadSha;
                if (string.IsNullOrEmpty(hash)) return;

                var ok = review.MergeRecommendation == true;
                var desc = ok
                    ? $"Score {review.OverallScore}/100 - no high severity issues"
                    : $"Score {review.OverallScore}/100 - {review.HighIssueCount} high severity issue(s)";

                await _api.PostBuildStatusAsync(token, pr.Repository.FullName, hash, ok ? "SUCCESSFUL" : "FAILED",
                    "ai-code-review", "AI Code Review",
                    string.IsNullOrEmpty(pr.GitHubPrUrl) ? _opt.SiteUrl : pr.GitHubPrUrl,
                    desc.Length > 120 ? desc[..120] : desc, ct);
            }
            catch (Exception ex) { _log.LogWarning(ex, "Bitbucket build status failed"); }
        }

        // ── formatting (Bitbucket Markdown: no tables, no <sub>) ─────────────────

        private static int Rank(string s) => s switch { "HIGH" => 0, "MEDIUM" => 1, "LOW" => 2, _ => 3 };
        private static string Icon(string s) => s switch { "HIGH" => "🔴", "MEDIUM" => "🟠", "LOW" => "🟡", _ => "💡" };

        private static string? RuleTitle(ReviewIssue i, IReadOnlyDictionary<int, string>? titles) =>
            i.RuleId is int id && titles != null && titles.TryGetValue(id, out var t) ? t : null;

        private static string CommentBody(ReviewIssue i, int version, string? ruleTitle)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"**{Icon(i.Severity)} {i.Severity}{(string.IsNullOrEmpty(i.Category) ? "" : " · " + i.Category)}**");
            if (ruleTitle != null) sb.AppendLine($"📏 *Team rule: {ruleTitle}*");
            sb.AppendLine();
            sb.AppendLine(i.Description);
            if (!string.IsNullOrWhiteSpace(i.Suggestion))
            {
                sb.AppendLine();
                sb.AppendLine($"💡 **Suggestion:** {i.Suggestion}");
            }
            sb.AppendLine();
            sb.Append($"— *AI Code Reviewer, review v{version}*");
            return sb.ToString();
        }

        private static string SummaryBody(Review r, List<ReviewIssue> rest, int repeated, int inlineCount)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"## 🤖 AI Code Review · v{r.Version}");
            sb.AppendLine();
            sb.AppendLine($"**Overall {r.OverallScore}/100** · Quality {r.CodeQualityScore} · Security {r.SecurityScore} · Maintainability {r.MaintainabilityScore}");
            sb.AppendLine();
            sb.AppendLine(r.MergeRecommendation == true
                ? "✅ **No blocking issues found.**"
                : $"⛔ **Merge not recommended** - {r.HighIssueCount} high severity issue(s).");
            sb.AppendLine();
            sb.AppendLine($"🔴 {r.HighIssueCount} high · 🟠 {r.MediumIssueCount} medium · 🟡 {r.LowIssueCount} low · 💡 {r.SuggestionCount} suggestions" +
                          (inlineCount > 0 ? $" — {inlineCount} posted inline." : ""));
            sb.AppendLine();
            if (!string.IsNullOrWhiteSpace(r.AiSummary)) { sb.AppendLine(r.AiSummary); sb.AppendLine(); }
            if (r.UsedRag && r.ContextChunkCount > 0)
                sb.AppendLine($"_Reviewed with codebase context: {r.ContextChunkCount} related code chunks from this repository._\n");

            if (rest.Count > 0)
            {
                sb.AppendLine("### Other findings");
                foreach (var i in rest.Take(40))
                {
                    var where = i.FileName == null ? "" : $" `{i.FileName}{(i.LineNumber != null ? ":" + i.LineNumber : "")}`";
                    sb.AppendLine($"- {Icon(i.Severity)} **{i.Severity}**{where} - {i.Description}");
                }
                if (rest.Count > 40) sb.AppendLine($"- _...and {rest.Count - 40} more findings in the dashboard._");
                sb.AppendLine();
            }
            if (repeated > 0)
                sb.AppendLine($"_{repeated} issue(s) reported in an earlier review are still present and were not re-posted._");

            var text = sb.ToString();
            return text.Length > 30000 ? text[..30000] : text;
        }
    }

}
