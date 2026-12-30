using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Options;
using OnePieceMap.Application.Common.Resilience;
using Polly;
using Polly.Registry;

namespace OnePieceMap.Api.Resilience;

public sealed class HybridWikiReadPipeline(
    HybridCache cache,
    ResiliencePipelineProvider<string> pipelineProvider,
    IOptions<CacheOptions> cacheOptions) : IWikiReadPipeline
{
    private readonly ResiliencePipeline _dbPipeline = pipelineProvider.GetPipeline(ResiliencePolicies.DbReadPipeline);

    public async ValueTask<T> ExecuteAsync<T>(
        string cacheKey,
        string[] tags,
        Func<CancellationToken, ValueTask<T>> factory,
        CancellationToken ct = default)
    {
        var options = cacheOptions.Value;

        if (!options.Enabled)
        {
            return await _dbPipeline.ExecuteAsync(factory, ct);
        }

        var ttl = TimeSpan.FromSeconds(options.DefaultTtlSeconds);
        var entryOptions = new HybridCacheEntryOptions
        {
            Expiration = ttl,
            LocalCacheExpiration = ttl,
        };

        ct.ThrowIfCancellationRequested();

        // The caller's token stops here on purpose. Concurrent misses share the first caller's factory,
        // which reads through that request's DbContext: if it hung up and left early, the context would
        // be disposed under everyone else still waiting. The pipeline's timeout bounds the wait.
        return await cache.GetOrCreateAsync(
            cacheKey,
            async token => await _dbPipeline.ExecuteAsync(factory, token),
            entryOptions,
            tags,
            CancellationToken.None);
    }

    public ValueTask InvalidateByTagAsync(string tag, CancellationToken ct = default)
        => cache.RemoveByTagAsync(tag, ct);
}
