using Models.DTOs;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Services.RepoSource
{
    public class RepoSourceFactory : IRepoSourceFactory
    {
        private readonly IReadOnlyList<IRepoSource> _sources;
        public RepoSourceFactory(IEnumerable<IRepoSource> sources) => _sources = sources.ToList();

        public IRepoSource For(string? provider) =>
            _sources.FirstOrDefault(s => s.Provider.Equals(string.IsNullOrEmpty(provider) ? ProviderIds.GitHub : provider,
                StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"No repository source for provider '{provider}'");
    }
}
