using Microsoft.Extensions.Diagnostics.HealthChecks;
using OnePieceMap.Infrastructure.HealthChecks;

namespace OnePieceMap.Tests.Unit;

public class DatabaseReadinessCacheTests
{
    private readonly ManualClock clock = new();
    private readonly DatabaseReadinessCache cache;
    private int probes;

    public DatabaseReadinessCacheTests() => cache = new DatabaseReadinessCache(clock);

    private Func<CancellationToken, Task<bool>> Probe(bool answer) => _ =>
    {
        probes++;
        return Task.FromResult(answer);
    };

    [Theory]
    [InlineData(true, HealthStatus.Healthy)]
    [InlineData(false, HealthStatus.Unhealthy)]
    public async Task GetAsync_KeepsTheAnswerForThreeSeconds_ThenAsksAgain(bool answer, HealthStatus expected)
    {
        Assert.Equal(expected, (await cache.GetAsync(Probe(answer))).Status);

        clock.Advance(TimeSpan.FromSeconds(2.9));
        Assert.Equal(expected, (await cache.GetAsync(Probe(!answer))).Status);
        Assert.Equal(1, probes);

        clock.Advance(TimeSpan.FromSeconds(0.1));
        Assert.NotEqual(expected, (await cache.GetAsync(Probe(!answer))).Status);
        Assert.Equal(2, probes);
    }

    [Fact]
    public async Task GetAsync_WhileOneIsProbing_TheOthersWaitForItsAnswer()
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = cache.GetAsync(_ => { probes++; return answer.Task; });
        var others = Enumerable.Range(0, 20).Select(_ => cache.GetAsync(Probe(false))).ToList();

        Assert.All(others, other => Assert.False(other.IsCompleted));
        answer.SetResult(true);

        Assert.All(await Task.WhenAll([first, .. others]), result => Assert.Equal(HealthStatus.Healthy, result.Status));
        Assert.Equal(1, probes);
    }

    // Otherwise, calling and hanging up in a loop would get past the cache.
    [Fact]
    public async Task GetAsync_CallerHangingUp_StillLeavesTheAnswerForTheOthers()
    {
        using var caller = new CancellationTokenSource();
        await cache.GetAsync(async token =>
        {
            probes++;
            await caller.CancelAsync();
            token.ThrowIfCancellationRequested();
            return true;
        }, caller.Token);

        Assert.Equal(HealthStatus.Healthy, (await cache.GetAsync(Probe(false))).Status);
        Assert.Equal(1, probes);
    }

    [Fact]
    public async Task GetAsync_DatabaseThatNeverAnswers_IsUnhealthyAfterTheTimeout()
    {
        var result = await cache.GetAsync(async token =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return true;
        }).WaitAsync(DatabaseReadinessCache.ProbeTimeout + TimeSpan.FromSeconds(5));

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
    }

    [Fact]
    public async Task GetAsync_ProbeThatThrows_IsUnhealthyAndCachedToo()
    {
        var result = await cache.GetAsync(_ => throw new InvalidOperationException("broken"));

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Equal(HealthStatus.Unhealthy, (await cache.GetAsync(Probe(true))).Status);
        Assert.Equal(0, probes);
    }

    private sealed class ManualClock : TimeProvider
    {
        private long now = 1;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => now;

        public void Advance(TimeSpan by) => now += by.Ticks;
    }
}
