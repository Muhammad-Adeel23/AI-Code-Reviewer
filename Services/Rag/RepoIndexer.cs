using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Repository.Rag;
using Services.RepoSource;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Services.Rag
{
    public class RepoIndexer : IRepoIndexer
    {
        private readonly IRepoIndexRepository _index;
        private readonly IRepoSourceFactory _sources;
        private readonly ICodeChunker _chunker;
        private readonly IEmbeddingService _embeddings;
        private readonly IVectorStore _vectors;
        private readonly RagOptions _opt;
        private readonly ILogger<RepoIndexer> _log;

        public RepoIndexer(IRepoIndexRepository index, IRepoSourceFactory sources, ICodeChunker chunker,
            IEmbeddingService embeddings, IVectorStore vectors, IOptions<RagOptions> opt, ILogger<RepoIndexer> log)
        {
            _index = index; _sources = sources; _chunker = chunker; _embeddings = embeddings;
            _vectors = vectors; _opt = opt.Value; _log = log;
        }

        public async Task IndexAsync(int repositoryId, bool force, CancellationToken ct = default)
        {
            var target = await _index.GetIndexTargetAsync(repositoryId, ct)
                         ?? throw new InvalidOperationException($"Repository {repositoryId} not found");
            var source = _sources.For("");

            var begin = await _index.BeginIndexingAsync(repositoryId, ct);

            try
            {
                await _vectors.EnsureCollectionAsync(ct);

                var headSha = await source.GetHeadShaAsync(target, ct);
                if (!force && begin.WasReady && begin.LastCommitSha == headSha)
                {
                    _log.LogInformation("Index {Repo}: already at {Sha}, nothing to do", target.FullName, headSha[..Math.Min(7, headSha.Length)]);
                    await _index.MarkUpToDateAsync(repositoryId, ct);
                    return;
                }

                var existing = await _index.GetFileHashesAsync(repositoryId, ct);

                // 1) download the archive once, keep only new/changed indexable files
                var (changed, seen) = await DownloadAsync(source, target, headSha, existing, force, ct);

                // 2) remove vectors of deleted + changed files
                var deleted = existing.Keys.Where(p => !seen.Contains(p)).ToList();
                var stale = deleted.Concat(changed.Keys.Where(existing.ContainsKey)).ToList();
                if (stale.Count > 0) await _vectors.DeleteByFilesAsync(repositoryId, stale, ct);

                // 3) chunk -> embed -> upsert (batched)
                var pending = new List<(string Path, CodeChunk Chunk)>();
                var chunkCounts = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var (path, file) in changed)
                {
                    var chunks = _chunker.Chunk(path, file.Content);
                    chunkCounts[path] = chunks.Count;
                    pending.AddRange(chunks.Select(c => (path, c)));
                }

                const int batchSize = 32;
                for (var i = 0; i < pending.Count; i += batchSize)
                {
                    ct.ThrowIfCancellationRequested();
                    var batch = pending.Skip(i).Take(batchSize).ToList();
                    var vectors = await _embeddings.EmbedAsync(
                        batch.Select(b => BuildEmbedText(b.Path, b.Chunk)).ToList(), isQuery: false, ct);

                    var points = batch.Select((b, k) => new VectorPoint(
                        QdrantVectorStore.PointId(repositoryId, b.Path, b.Chunk.Index),
                        vectors[k],
                        new Dictionary<string, object?>
                        {
                            ["repo_id"] = repositoryId,
                            ["file_path"] = b.Path,
                            ["start_line"] = b.Chunk.StartLine,
                            ["end_line"] = b.Chunk.EndLine,
                            ["symbols"] = b.Chunk.Symbols,
                            ["content"] = b.Chunk.Content
                        })).ToList();

                    await _vectors.UpsertAsync(points, ct);
                    if (_opt.EmbedDelayMs > 0) await Task.Delay(_opt.EmbedDelayMs, ct);
                }

                // 4) persist per-file hashes + state (so the next run only touches what changed)
                var records = changed.Select(kv => new IndexedFileRecord(kv.Key, kv.Value.Hash, chunkCounts[kv.Key])).ToList();
                await _index.CompleteIndexingAsync(repositoryId, headSha, records, deleted, ct);

                _log.LogInformation("Index {Repo} ({Provider}) done: {Changed} changed, {Deleted} deleted, {Chunks} chunks embedded",
                    target.FullName, "target.Provider", changed.Count, deleted.Count, pending.Count);
            }   
            catch (Exception ex)
            {
                _log.LogError(ex, "Indexing failed for {Repo}", target.FullName);
                try { await _index.FailIndexingAsync(repositoryId, ex.Message); } catch { /* ignore */ }
                throw;
            }
        }

        private static string BuildEmbedText(string path, CodeChunk c) =>
            $"// File: {path}\n// Symbols: {string.Join(", ", c.Symbols)}\n{c.Content}";

        private async Task<(Dictionary<string, (string Content, string Hash)> Changed, HashSet<string> Seen)>
            DownloadAsync(IRepoSource source, IndexTarget target, string sha, Dictionary<string, string> existing,
                          bool force, CancellationToken ct)
        {
            var changed = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            long total = 0;
            var truncated = false;

            await using var archive = await source.OpenArchiveAsync(target, sha, ct);
            await using var gz = new GZipStream(archive.Stream, CompressionMode.Decompress);
            await using var tar = new TarReader(gz);

            TarEntry? entry;
            while ((entry = await tar.GetNextEntryAsync(copyData: false, ct)) is not null)
            {
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) continue;

                var slash = entry.Name.IndexOf('/');
                if (slash < 0) continue;
                var path = entry.Name[(slash + 1)..];                   // strip the single top-level folder

                if (path.Length > 500 || entry.DataStream is null) continue;
                if (!_chunker.IsIndexable(path, entry.Length)) continue;
                if (seen.Count >= _opt.MaxFilesPerIndex || total + entry.Length > _opt.MaxTotalBytes)
                {
                    truncated = true;
                    continue;
                }

                using var ms = new MemoryStream((int)entry.Length);
                await entry.DataStream.CopyToAsync(ms, ct);
                var bytes = ms.ToArray();
                if (Array.IndexOf(bytes, (byte)0) >= 0) continue;       // binary file

                seen.Add(path);
                var hash = Convert.ToHexString(SHA256.HashData(bytes));
                if (!force && existing.TryGetValue(path, out var old) && old == hash) continue;

                changed[path] = (Encoding.UTF8.GetString(bytes), hash);
                total += bytes.Length;
            }

            if (truncated)
                _log.LogWarning("Index {Repo}: limits reached (MaxFilesPerIndex/MaxTotalBytes) - some files were skipped", target.FullName);

            return (changed, seen);
        }
    }
}
