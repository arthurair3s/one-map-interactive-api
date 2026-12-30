using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using OnePieceMap.Application.Common.Resilience;
using OnePieceMap.Application.Features.Sagas;
using OnePieceMap.Application.Features.Wiki;
using OnePieceMap.Infrastructure.Data;

namespace OnePieceMap.Tests.Integration;

[Collection("Api")]
public class ResilienceTests(ApiFactoryFixture fixture)
{
    private WebApplicationFactory<Program> CreateCustomFactory(
        Dictionary<string, string?> settings,
        Action<IServiceCollection>? configureServices = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                var merged = new Dictionary<string, string?>(settings)
                {
                    ["ConnectionStrings:DefaultConnection"] = fixture.ConnectionString,
                    ["Cors:AllowedOrigins:0"] = "http://localhost:3000",
                };
                config.AddInMemoryCollection(merged);
            });

            if (configureServices is not null)
            {
                builder.ConfigureTestServices(configureServices);
            }
        });

    [Fact]
    public async Task RateLimit_ExceedingWikiBootLimit_Returns429WithRetryAfterProblemDetailsAndCors()
    {
        await using var factory = CreateCustomFactory(new()
        {
            ["RateLimiting:WikiBoot:PermitLimit"] = "2",
            ["RateLimiting:WikiBoot:WindowSeconds"] = "60",
            ["RateLimiting:WikiBoot:SegmentsPerWindow"] = "6",
        });
        var client = factory.CreateClient();

        for (var i = 0; i < 2; i++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/wiki/map");
            req.Headers.Add("X-Forwarded-For", "198.51.100.10");
            req.Headers.Add("Origin", "http://localhost:3000");
            var ok = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        using var blockedReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/wiki/map");
        blockedReq.Headers.Add("X-Forwarded-For", "198.51.100.10");
        blockedReq.Headers.Add("Origin", "http://localhost:3000");
        var blocked = await client.SendAsync(blockedReq);

        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.True(blocked.Headers.TryGetValues("Retry-After", out var retryAfterValues));
        Assert.True(int.TryParse(retryAfterValues.Single(), out var retrySeconds) && retrySeconds >= 1);

        Assert.True(blocked.Headers.TryGetValues("Access-Control-Allow-Origin", out var allowOrigin));
        Assert.Equal("http://localhost:3000", allowOrigin.Single());
        Assert.True(blocked.Headers.TryGetValues("Access-Control-Expose-Headers", out var exposeHeaders));
        Assert.Contains("Retry-After", exposeHeaders.SelectMany(h => h.Split(',')).Select(h => h.Trim()));

        var problem = await blocked.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(429, problem.Status);
    }

    [Fact]
    public async Task RateLimit_IsolatesDistinctIps_AndBlocksLeftSideXForwardedForSpoofing()
    {
        await using var factory = CreateCustomFactory(new()
        {
            ["Proxy:TrustForwardedHeaders"] = "true",
            ["Proxy:ForwardLimit"] = "1",
            ["RateLimiting:WikiBoot:PermitLimit"] = "1",
            ["RateLimiting:WikiBoot:WindowSeconds"] = "60",
            ["RateLimiting:WikiBoot:SegmentsPerWindow"] = "6",
        });
        var client = factory.CreateClient();

        // Client A consumes its permit; spoofed left-side IP must not escape the rightmost proxy IP.
        using (var first = new HttpRequestMessage(HttpMethod.Get, "/api/v1/wiki/sagas"))
        {
            first.Headers.Add("X-Forwarded-For", "10.0.0.1, 203.0.113.10");
            var res = await client.SendAsync(first);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        using (var spoofed = new HttpRequestMessage(HttpMethod.Get, "/api/v1/wiki/sagas"))
        {
            spoofed.Headers.Add("X-Forwarded-For", "10.0.0.99, 203.0.113.10");
            var res = await client.SendAsync(spoofed);
            Assert.Equal(HttpStatusCode.TooManyRequests, res.StatusCode);
        }

        // Distinct rightmost IP (Client B) has its own independent bucket.
        using (var otherIp = new HttpRequestMessage(HttpMethod.Get, "/api/v1/wiki/sagas"))
        {
            otherIp.Headers.Add("X-Forwarded-For", "10.0.0.99, 203.0.113.20");
            var res = await client.SendAsync(otherIp);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }
    }

    [Fact]
    public async Task GlobalBulkhead_RejectsExcessConcurrency_WhileOperationalEndpointsStayExempt()
    {
        var gate = new BlockingWikiReadPipeline();
        await using var factory = CreateCustomFactory(
            new()
            {
                ["RateLimiting:GlobalConcurrencyLimit"] = "1",
                ["RateLimiting:QueueLimit"] = "0",
            },
            services =>
            {
                services.RemoveAll<IWikiReadPipeline>();
                services.AddSingleton<IWikiReadPipeline>(gate);
            });
        var client = factory.CreateClient();
        gate.ArmBlocking();

        var inflightTask = client.GetAsync("/api/v1/wiki/map");
        await gate.Entered.WaitAsync(TimeSpan.FromSeconds(5));

        try
        {
            // Bulkhead is full (1/1): another API request fails fast with 429 + Retry-After.
            var rejected = await client.GetAsync("/api/v1/wiki/sagas");
            Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
            Assert.True(rejected.Headers.Contains("Retry-After"));

            // Operational probes bypass GlobalLimiter completely.
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/ready")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/version")).StatusCode);
        }
        finally
        {
            gate.Release();
        }

        var inflight = await inflightTask;
        Assert.Equal(HttpStatusCode.OK, inflight.StatusCode);
    }

    [Fact]
    public async Task CircuitBreaker_IgnoresNotFound_OpensOnTransientDbFailures_AndRecoversHalfOpen()
    {
        var interceptor = new FaultingDbInterceptor();
        await using var factory = CreateCustomFactory(
            new()
            {
                ["Cache:Enabled"] = "false",
                ["CircuitBreaker:MaxRetryAttempts"] = "0",
                ["CircuitBreaker:MinimumThroughput"] = "2",
                // The 404s and the 200 below count as successes in the same window: 2 failures in 7 calls.
                ["CircuitBreaker:FailureRatio"] = "0.25",
                ["CircuitBreaker:SamplingDurationSeconds"] = "30",
                ["CircuitBreaker:BreakDurationSeconds"] = "2",
                ["CircuitBreaker:TimeoutSeconds"] = "5",
            },
            services =>
            {
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.AddDbContext<AppDbContext>(options =>
                    options.UseNpgsql(fixture.ConnectionString).AddInterceptors(interceptor));
            });
        var client = factory.CreateClient();

        // 1. Repeated 404 NotFoundException must NEVER trip the circuit breaker.
        for (var i = 0; i < 4; i++)
        {
            var notFound = await client.GetAsync("/api/v1/wiki/islands/does-not-exist/details?arcId=1");
            Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/wiki/map")).StatusCode);

        // 2. Transient DB failures open the circuit after reaching MinimumThroughput (2).
        interceptor.ResetCount();
        interceptor.ShouldFail = true;

        for (var i = 0; i < 2; i++)
        {
            var failed = await client.GetAsync("/api/v1/wiki/map");
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        }

        var countWhenOpened = interceptor.CommandCount;
        Assert.True(countWhenOpened >= 2);

        // 3. While open, requests fail fast with 503 + Retry-After + CORS without hitting the DB.
        using var openReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/wiki/map");
        openReq.Headers.Add("Origin", "http://localhost:3000");
        var openResp = await client.SendAsync(openReq);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, openResp.StatusCode);
        Assert.Equal(countWhenOpened, interceptor.CommandCount);
        Assert.True(openResp.Headers.TryGetValues("Retry-After", out var retryValues));
        Assert.Equal("2", retryValues.Single());
        Assert.True(openResp.Headers.TryGetValues("Access-Control-Allow-Origin", out var corsOrigin));
        Assert.Equal("http://localhost:3000", corsOrigin.Single());
        var problem = await openResp.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(503, problem.Status);

        // 4. After BreakDuration elapses and DB recovers, circuit transitions Half-Open -> Closed.
        interceptor.ShouldFail = false;
        await Task.Delay(TimeSpan.FromMilliseconds(2200));

        var recovered = await client.GetAsync("/api/v1/wiki/map");
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
    }

    [Fact]
    public async Task SlowDatabase_ExceedingAttemptTimeout_Returns504WithProblemDetailsAndCors()
    {
        var interceptor = new FaultingDbInterceptor();
        await using var factory = CreateCustomFactory(
            new()
            {
                ["CircuitBreaker:MaxRetryAttempts"] = "0",
                ["CircuitBreaker:TimeoutSeconds"] = "1",
            },
            services =>
            {
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.AddDbContext<AppDbContext>(options =>
                    options.UseNpgsql(fixture.ConnectionString).AddInterceptors(interceptor));
            });
        var client = factory.CreateClient();
        interceptor.ShouldHang = true;

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/wiki/map");
        request.Headers.Add("Origin", "http://localhost:3000");
        var response = await client.SendAsync(request).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("http://localhost:3000", response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(504, problem.Status);
        Assert.Equal("Gateway Timeout", problem.Title);

        // The failure isn't cached: once the database answers again, so does the route.
        interceptor.ShouldHang = false;
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/wiki/map")).StatusCode);
    }

    [Fact]
    public async Task CircuitBreaker_IgnoresFailuresCausedByClientCancellation()
    {
        await using var factory = CreateCustomFactory(new()
        {
            ["Cache:Enabled"] = "false",
            ["CircuitBreaker:MaxRetryAttempts"] = "0",
            ["CircuitBreaker:MinimumThroughput"] = "2",
        });
        var pipeline = factory.Services.GetRequiredService<IWikiReadPipeline>();

        for (var i = 0; i < 4; i++)
        {
            using var client = new CancellationTokenSource();
            Exception failure = i % 2 == 0
                ? new OperationCanceledException()
                : new NpgsqlException("Connection torn down by the cancellation");

            await Assert.ThrowsAnyAsync<Exception>(async () => await pipeline.ExecuteAsync<int>("k", ["wiki"], _ =>
            {
                client.Cancel();
                throw failure;
            }, client.Token));
        }

        Assert.Equal(1, await pipeline.ExecuteAsync("k", ["wiki"], _ => ValueTask.FromResult(1)));
    }

    [Fact]
    public async Task HybridCache_FirstCallerHangingUp_DoesNotBreakTheOthersWaitingOnTheSameKey()
    {
        await using var factory = CreateCustomFactory([]);
        var pipeline = factory.Services.GetRequiredService<IWikiReadPipeline>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var firstCaller = new CancellationTokenSource();

        var first = pipeline.ExecuteAsync("shared", ["wiki"], async token =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            return 1;
        }, firstCaller.Token).AsTask();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = pipeline.ExecuteAsync("shared", ["wiki"], _ => ValueTask.FromResult(2)).AsTask();

        await firstCaller.CancelAsync();
        await Task.Delay(100);

        // Still in the request, so its DbContext is still alive for the shared factory.
        Assert.False(first.IsCompleted);

        release.SetResult();
        Assert.Equal(1, await first);
        Assert.Equal(1, await second);
    }

    [Fact]
    public async Task HybridCache_StopsGrowingAtTheConfiguredSize()
    {
        await using var factory = CreateCustomFactory(new() { ["Cache:MaxSizeMegabytes"] = "1" });
        var pipeline = factory.Services.GetRequiredService<IWikiReadPipeline>();
        var executions = 0;

        async Task ReadAsync(string key) => await pipeline.ExecuteAsync(key, ["wiki"], _ =>
        {
            executions++;
            return ValueTask.FromResult(new List<string> { new('x', 400_000) });
        });

        await ReadAsync("a");
        await ReadAsync("a");
        Assert.Equal(1, executions);

        for (var i = 0; i < 10; i++)
        {
            await ReadAsync($"filler-{i}");
        }

        var cache = (MemoryCache)factory.Services.GetRequiredService<IMemoryCache>();
        Assert.InRange(cache.Count, 1, 2);
    }

    [Fact]
    public void EveryRead_HasTheExpectedRateLimitPolicy()
    {
        var reads = fixture.PublicApi.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<ControllerActionDescriptor>() is not null)
            .ToDictionary(
                e => e.RoutePattern.RawText!.TrimStart('/').ToLowerInvariant(),
                e => e.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName);

        string[] boot = ["api/v1/wiki/map", "api/v1/wiki/arcs", "api/v1/wiki/sagas"];

        Assert.All(boot, route => Assert.Equal("wiki-boot", reads[route]));
        Assert.Contains("api/v1/islands", reads.Keys);
        Assert.All(reads.Where(r => !boot.Contains(r.Key)), read => Assert.Equal("wiki-details", read.Value));
    }

    [Fact]
    public async Task HybridCache_ServesRepeatedWikiReadsWithoutHittingDb_AndInvalidatesOnWrite()
    {
        var interceptor = new FaultingDbInterceptor();
        await using var factory = CreateCustomFactory(
            new()
            {
                ["Api:WritesEnabled"] = "true",
                ["Cache:Enabled"] = "true",
                ["Cache:DefaultTtlSeconds"] = "300",
                ["Cache:HttpMaxAgeSeconds"] = "300",
                ["Cache:HttpStaleWhileRevalidateSeconds"] = "600",
            },
            services =>
            {
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.AddDbContext<AppDbContext>(options =>
                    options.UseNpgsql(fixture.ConnectionString).AddInterceptors(interceptor));
            });
        var client = factory.CreateClient();
        interceptor.ResetCount();

        // First read populates HybridCache and emits HTTP Cache-Control.
        var first = await client.GetAsync("/api/v1/wiki/sagas");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("public, max-age=300, stale-while-revalidate=600", first.Headers.CacheControl?.ToString());
        var queriesAfterFirstRead = interceptor.CommandCount;
        Assert.True(queriesAfterFirstRead > 0);

        // Second read is served from HybridCache without executing any SQL query.
        var second = await client.GetAsync("/api/v1/wiki/sagas");
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(queriesAfterFirstRead, interceptor.CommandCount);

        // A rejected write leaves the cache alone.
        var rejectedWrite = await client.PostAsJsonAsync("/api/v1/sagas", new CreateSagaDto("", "", Order: 9999));
        Assert.Equal(HttpStatusCode.BadRequest, rejectedWrite.StatusCode);
        var queriesAfterRejectedWrite = interceptor.CommandCount;
        await client.GetAsync("/api/v1/wiki/sagas");
        Assert.Equal(queriesAfterRejectedWrite, interceptor.CommandCount);

        // A successful write (POST /api/v1/sagas) automatically invalidates the "wiki" tag.
        var slug = $"cache-test-{Guid.NewGuid():N}";
        var createResp = await client.PostAsJsonAsync(
            "/api/v1/sagas",
            new CreateSagaDto($"Cache Test {slug}", slug, Order: 9999));
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var created = await createResp.Content.ReadFromJsonAsync<SagaDto>();
        Assert.NotNull(created);

        try
        {
            var queriesBeforeRefresh = interceptor.CommandCount;
            var refreshed = await client.GetFromJsonAsync<List<WikiSagaDto>>("/api/v1/wiki/sagas");
            Assert.NotNull(refreshed);
            Assert.Contains(refreshed, s => s.Slug == slug);
            Assert.True(interceptor.CommandCount > queriesBeforeRefresh);
        }
        finally
        {
            await client.DeleteAsync($"/api/v1/sagas/{created.Id}");
        }
    }

    private sealed class BlockingWikiReadPipeline : IWikiReadPipeline
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _blockNext;

        public Task Entered => _entered.Task;

        public void ArmBlocking() => _blockNext = true;

        public void Release() => _release.TrySetResult();

        public async ValueTask<T> ExecuteAsync<T>(
            string cacheKey,
            string[] tags,
            Func<CancellationToken, ValueTask<T>> factory,
            CancellationToken ct = default)
        {
            if (_blockNext)
            {
                _blockNext = false;
                _entered.TrySetResult();
                await _release.Task.WaitAsync(ct);
            }

            return await factory(ct);
        }

        public ValueTask InvalidateByTagAsync(string tag, CancellationToken ct = default)
            => ValueTask.CompletedTask;
    }

    private sealed class FaultingDbInterceptor : DbCommandInterceptor
    {
        private int _commandCount;

        public bool ShouldFail { get; set; }

        public bool ShouldHang { get; set; }

        public int CommandCount => Volatile.Read(ref _commandCount);

        public void ResetCount() => Interlocked.Exchange(ref _commandCount, 0);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _commandCount);

            if (ShouldFail)
            {
                throw new NpgsqlException("Simulated transient PostgreSQL outage");
            }

            if (ShouldHang)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return await base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
