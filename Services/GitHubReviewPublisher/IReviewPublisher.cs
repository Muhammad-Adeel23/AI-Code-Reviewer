using Models.Entities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Services.GitHubReviewPublisher
{
    public interface IReviewPublisher
    {
        string Provider { get; }
        Task PostAsync(Models.Entities.PullRequest pr, Review review, IReadOnlyList<ReviewIssue> issues,
            IReadOnlyDictionary<int, string>? ruleTitles, CancellationToken ct = default);
    }
}
