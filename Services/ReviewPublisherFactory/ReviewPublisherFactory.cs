using Models.DTOs;
using Services.GitHubReviewPublisher;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Services.ReviewPublisherFactory
{
    public class ReviewPublisherFactory : IReviewPublisherFactory
    {
        private readonly IReadOnlyList<IReviewPublisher> _publishers;
        public ReviewPublisherFactory(IEnumerable<IReviewPublisher> publishers) => _publishers = publishers.ToList();

        public IReviewPublisher? For(string? provider) =>
            _publishers.FirstOrDefault(p => p.Provider.Equals(string.IsNullOrEmpty(provider) ? ProviderIds.GitHub : provider,
                StringComparison.OrdinalIgnoreCase));
    }
}
