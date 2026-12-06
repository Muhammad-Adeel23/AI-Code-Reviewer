
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Services.Rag
{
    public class EmbeddingService : IEmbeddingService
    {
        private const int MaxInputChars = 6000;
        private const int OvHMaxBatchSize = 25;
        private const int AnonymousRequestIntervalSeconds = 31;

        private static readonly SemaphoreSlim AnonymousRequestLock = new(1, 1);
        private static DateTimeOffset _nextAnonymousRequestUtc =
            DateTimeOffset.MinValue;

        private readonly IHttpClientFactory _http;
        private readonly EmbeddingOptions _opt;
        private readonly ILogger<EmbeddingService> _log;

        public EmbeddingService(
            IHttpClientFactory http,
            IOptions<EmbeddingOptions> opt,
            ILogger<EmbeddingService> log)
        {
            _http = http;
            _opt = opt.Value;
            _log = log;
        }


        public async Task<List<float[]>> EmbedAsync(
            IReadOnlyList<string> texts,
            bool isQuery,
            CancellationToken ct = default)
        {
            if (texts == null || texts.Count == 0)
                return new List<float[]>();

            var provider = _opt.Provider?.Trim();

            var isOvh = string.Equals(
                provider, "OVHcloud",
                StringComparison.OrdinalIgnoreCase);

            var isCloudflare = string.Equals(
                provider, "Cloudflare",
                StringComparison.OrdinalIgnoreCase);

            var isOpenAi = string.Equals(
                provider, "OpenAI",
                StringComparison.OrdinalIgnoreCase);

            var isGemini = string.Equals(
                provider, "Gemini",
                StringComparison.OrdinalIgnoreCase);

            if (!isOvh && !isCloudflare && !isOpenAi && !isGemini)
                throw new NotSupportedException(
                    $"Embedding provider '{provider}' is not supported.");

            // Only OVH anonymous access can work without an API key.
            if (!isOvh && string.IsNullOrWhiteSpace(_opt.ApiKey))
                throw new InvalidOperationException(
                    "Embedding:ApiKey is not configured.");

            var configuredBatchSize = Math.Max(1, _opt.BatchSize);

            var batchSize = isOvh
                ? Math.Min(configuredBatchSize, OvHMaxBatchSize)
                : configuredBatchSize;

            var result = new List<float[]>(texts.Count);

            for (var i = 0; i < texts.Count; i += batchSize)
            {
                ct.ThrowIfCancellationRequested();

                var batch = texts
                    .Skip(i)
                    .Take(batchSize)
                    .Select(t => string.IsNullOrWhiteSpace(t)
                        ? " "
                        : HttpRetry.Truncate(t, MaxInputChars))
                    .ToList();

                List<float[]> vectors;

                if (isGemini)
                {
                    vectors = await GeminiAsync(batch, isQuery, ct);
                }
                else
                {
                    vectors = await OpenAiCompatibleAsync(
                        batch,
                        ct,
                        isOvh);
                }

                if (vectors.Count != batch.Count)
                {
                    throw new InvalidOperationException(
                        $"Embedding API returned {vectors.Count} vectors " +
                        $"for {batch.Count} inputs.");
                }

                foreach (var vector in vectors)
                {
                    if (vector.Length != _opt.Dimensions)
                    {
                        throw new InvalidOperationException(
                            $"Embedding dimension mismatch. " +
                            $"Expected {_opt.Dimensions}, received {vector.Length}.");
                    }
                }

                result.AddRange(vectors);
            }

            return result;
        }


        // ---------------------------------------------------------
        // OVH anonymous rate-limit protection
        // ---------------------------------------------------------

        private static async Task WaitForAnonymousOvhSlotAsync(
            CancellationToken ct)
        {
            await AnonymousRequestLock.WaitAsync(ct);

            try
            {
                var now = DateTimeOffset.UtcNow;
                var remaining = _nextAnonymousRequestUtc - now;

                if (remaining > TimeSpan.Zero)
                    await Task.Delay(remaining, ct);

                _nextAnonymousRequestUtc =
                    DateTimeOffset.UtcNow.AddSeconds(
                        AnonymousRequestIntervalSeconds);
            }
            finally
            {
                AnonymousRequestLock.Release();
            }
        }

        // ---------------------------------------------------------
        // OVHcloud BGE-M3 / OpenAI-compatible embeddings
        // ---------------------------------------------------------

        private async Task<List<float[]>> OpenAiCompatibleAsync(
            List<string> batch,
            CancellationToken ct,
            bool isOvh)
        {
            var defaultBaseUrl = isOvh
                ? "https://oai.endpoints.kepler.ai.cloud.ovh.net/v1"
                : "https://api.openai.com/v1";

            var baseUrl = string.IsNullOrWhiteSpace(_opt.BaseUrl)
                ? defaultBaseUrl
                : _opt.BaseUrl.TrimEnd('/');

            var model = string.IsNullOrWhiteSpace(_opt.Model)
                ? (isOvh ? "bge-m3" : "text-embedding-3-small")
                : _opt.Model.Trim();

            var payload = new
            {
                model,
                input = batch
            };

            var json = JsonSerializer.Serialize(payload);

            // OVH anonymous access: 2 requests/minute per IP/model.
            // Authenticated requests do not use this delay.
            if (isOvh && string.IsNullOrWhiteSpace(_opt.ApiKey))
            {
                await WaitForAnonymousOvhSlotAsync(ct);
            }

            var (status, body) = await HttpRetry.SendAsync(
                _http,
                () =>
                {
                    var req = new HttpRequestMessage(
                        HttpMethod.Post,
                        $"{baseUrl}/embeddings")
                    {
                        Content = new StringContent(
                            json,
                            Encoding.UTF8,
                            "application/json")
                    };

                    if (!string.IsNullOrWhiteSpace(_opt.ApiKey))
                    {
                        req.Headers.Authorization =
                            new AuthenticationHeaderValue(
                                "Bearer",
                                _opt.ApiKey);
                    }

                    return req;
                },
                _log,
                ct);

            if ((int)status >= 400)
            {
                throw new InvalidOperationException(
                    $"Embedding API error {(int)status}: " +
                    $"{HttpRetry.Truncate(body, 500)}");
            }

            using var doc = JsonDocument.Parse(body);

            return doc.RootElement
                .GetProperty("data")
                .EnumerateArray()
                .OrderBy(d => d.GetProperty("index").GetInt32())
                .Select(d =>
                {
                    var values = d.GetProperty("embedding")
                        .EnumerateArray()
                        .Select(v => v.GetSingle())
                        .ToArray();

                    return Normalize(values);
                })
                .ToList();
        }

        // ---------------------------------------------------------
        // Gemini embeddings (existing provider)
        // ---------------------------------------------------------

        private async Task<List<float[]>> GeminiAsync(
            List<string> batch,
            bool isQuery,
            CancellationToken ct)
        {
            var baseUrl = string.IsNullOrWhiteSpace(_opt.BaseUrl)
                ? "https://generativelanguage.googleapis.com/v1beta"
                : _opt.BaseUrl.TrimEnd('/');

            var model = string.IsNullOrWhiteSpace(_opt.Model)
                ? "gemini-embedding-001"
                : _opt.Model;

            var url = $"{baseUrl}/models/{model}:batchEmbedContents";

            var payload = new
            {
                requests = batch.Select(t =>
                    new Dictionary<string, object>
                    {
                        ["model"] = $"models/{model}",
                        ["content"] = new
                        {
                            parts = new[] { new { text = t } }
                        },
                        ["taskType"] = isQuery
                            ? "RETRIEVAL_QUERY"
                            : "RETRIEVAL_DOCUMENT",
                        ["outputDimensionality"] = _opt.Dimensions
                    }).ToList()
            };

            var json = JsonSerializer.Serialize(payload);

            var (status, body) = await HttpRetry.SendAsync(
                _http,
                () =>
                {
                    var req = new HttpRequestMessage(
                        HttpMethod.Post,
                        url)
                    {
                        Content = new StringContent(
                            json,
                            Encoding.UTF8,
                            "application/json")
                    };

                    req.Headers.Add("x-goog-api-key", _opt.ApiKey);

                    return req;
                },
                _log,
                ct);

            if ((int)status >= 400)
            {
                throw new InvalidOperationException(
                    $"Gemini embedding error {(int)status}: " +
                    $"{HttpRetry.Truncate(body, 500)}");
            }

            using var doc = JsonDocument.Parse(body);

            return doc.RootElement
                .GetProperty("embeddings")
                .EnumerateArray()
                .Select(emb =>
                {
                    var values = emb.GetProperty("values")
                        .EnumerateArray()
                        .Select(v => v.GetSingle())
                        .ToArray();

                    return Normalize(values);
                })
                .ToList();
        }

        // ---------------------------------------------------------
        // Vector normalization
        // ---------------------------------------------------------

        private static float[] Normalize(float[] vector)
        {
            double sum = 0;

            foreach (var value in vector)
                sum += (double)value * value;

            var norm = Math.Sqrt(sum);

            if (norm < 1e-12)
                return vector;

            var normalized = new float[vector.Length];

            for (var i = 0; i < vector.Length; i++)
                normalized[i] = (float)(vector[i] / norm);

            return normalized;
        }
    }
}
