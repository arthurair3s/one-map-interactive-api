using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace OnePieceMap.Infrastructure.HealthChecks;

// /ready is public and has no rate limit, and each probe opens a connection of its own, outside the pool.
// Singleton: the check itself is created per request, so what it shares has to live here. It never holds a
// DbContext, only runs the probe of whichever request gets here first.
public sealed class DatabaseReadinessCache(TimeProvider timeProvider)
{
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(2);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile Entry? _last;

    public async Task<HealthCheckResult> GetAsync(Func<CancellationToken, Task<bool>> probe, CancellationToken ct = default)
    {
        if (TryGetFresh(out var cached))
        {
            return cached;
        }

        await _gate.WaitAsync(ct);
        try
        {
            // Whoever was waiting takes the answer of the one that was probing.
            if (TryGetFresh(out cached))
            {
                return cached;
            }

            var result = await ProbeAsync(probe);
            _last = new Entry(result, timeProvider.GetTimestamp());
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    // Only the timeout stops a probe, not the caller: otherwise hanging up early would leave nothing cached, and
    // calling and hanging up in a loop would get past the cache.
    private static async Task<HealthCheckResult> ProbeAsync(Func<CancellationToken, Task<bool>> probe)
    {
        using var timeout = new CancellationTokenSource(ProbeTimeout);
        try
        {
            return await probe(timeout.Token)
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("Não foi possível conectar ao banco.");
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy("O banco não respondeu a tempo.");
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("Não foi possível conectar ao banco.", exception);
        }
    }

    private bool TryGetFresh(out HealthCheckResult result)
    {
        var last = _last;
        result = last?.Result ?? default;
        return last is not null && timeProvider.GetElapsedTime(last.Timestamp) < Ttl;
    }

    private sealed record Entry(HealthCheckResult Result, long Timestamp);
}
