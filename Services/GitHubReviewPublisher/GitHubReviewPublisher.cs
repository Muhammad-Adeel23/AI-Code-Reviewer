using Microsoft.Extensions.Logging;
using Models.DTOs;
using Models.Entities;
using Services.GitHubPoster;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Services.GitHubReviewPublisher
{
    public class GitHubReviewPublisher : IReviewPublisher
    {
        private readonly IGitHubReviewPoster _poster;
        private readonly ILogger<GitHubReviewPublisher> _log;

        public GitHubReviewPublisher(IGitHubReviewPoster poster, ILogger<GitHubReviewPublisher> log)
        {
            _poster = poster; _log = log;
        }

        public string Provider => ProviderIds.GitHub;

        public async Task PostAsync(Models.Entities.PullRequest pr, Review review, IReadOnlyList<ReviewIssue> issues,
            IReadOnlyDictionary<int, string>? ruleTitles, CancellationToken ct = default)
        {
            var token = pr.Repository.Owner?.GitHubAccessToken;
            if (string.IsNullOrEmpty(token))
            {
                _log.LogWarning("PR #{Num}: repo owner has no GitHub token - nothing posted", pr.Number);
                return;
            }
            await _poster.PostAsync(pr, review, issues, token, ruleTitles, ct);
        }
    }

}
