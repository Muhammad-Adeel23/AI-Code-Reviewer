using Services.GitHubReviewPublisher;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Services.ReviewPublisherFactory
{
    public interface IReviewPublisherFactory
    {
        IReviewPublisher? For(string? provider);
    }
}
