using Repository.Rag;
using Services.Archieve;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Services.RepoSource
{
    public interface IRepoSource
    {
        string Provider { get; }
        Task<string> GetHeadShaAsync(IndexTarget target, CancellationToken ct);
        /// <summary>tar.gz of the repository at <paramref name="sha"/>, with ONE top-level folder (stripped by the indexer).</summary>
        Task<ArchiveHandle> OpenArchiveAsync(IndexTarget target, string sha, CancellationToken ct);
    }
}
