using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Npgsql;
using OnePieceMap.Application.Common.Exceptions;
using OnePieceMap.Application.Common.Resilience;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using Polly.Timeout;

namespace OnePieceMap.Api.Resilience;

public static class ResilienceExtensions
{
    private static readonly PathString HealthPath = "/health";
    private static readonly PathString ReadyPath = "/ready";
    private static readonly PathString VersionPath = "/version";

    public static IServiceCollection AddApiResilience(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ProxyOptions>(configuration.GetSection(ProxyOptions.SectionName));
        services.Configure<RateLimitingOptions>(configuration.GetSection(RateLimitingOptions.SectionName));
        services.Configure<CircuitBreakerOptions>(configuration.GetSection(CircuitBreakerOptions.SectionName));
        services.Configure<CacheOptions>(configuration.GetSection(CacheOptions.SectionName));

        // Settings are resolved through IOptions, never read from IConfiguration here: sources added
        // while the host is built (WebApplicationFactory, for one) would be silently ignored.
        services.AddOptions<ForwardedHeadersOptions>().Configure<IOptions<ProxyOptions>>((options, proxy) =>
        {
            var proxyOptions = proxy.Value;

            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = proxyOptions.ForwardLimit;

            if (proxyOptions.TrustForwardedHeaders)
            {
                options.KnownIPNetworks.Clear();
                options.KnownProxies.Clear();
            }
        });

        // Query values the caller picks freely (?sagaId=, ?arcId=) are part of the cache keys, so the
        // memory they can fill needs a ceiling. HybridCache reports each entry's size in bytes.
        services.AddMemoryCache();
        services.AddOptions<MemoryCacheOptions>().Configure<IOptions<CacheOptions>>((options, cache) =>
            options.SizeLimit = cache.Value.MaxSizeMegabytes * 1024L * 1024L);
        services.AddHybridCache();

        services.AddResiliencePipeline(ResiliencePolicies.DbReadPipeline, (pipelineBuilder, pipelineContext) =>
        {
            var cbOptions = pipelineContext.ServiceProvider.GetRequiredService<IOptions<CircuitBreakerOptions>>().Value;

            pipelineBuilder.AddCircuitBreaker(new CircuitBreakerStrategyOptions
            {
                ShouldHandle = args =>
                    ValueTask.FromResult(ShouldHandle(args.Outcome.Exception, args.Context)),
                FailureRatio = cbOptions.FailureRatio,
                MinimumThroughput = cbOptions.MinimumThroughput,
                SamplingDuration = TimeSpan.FromSeconds(cbOptions.SamplingDurationSeconds),
                BreakDuration = TimeSpan.FromSeconds(cbOptions.BreakDurationSeconds),
            });

            if (cbOptions.MaxRetryAttempts > 0)
            {
                pipelineBuilder.AddRetry(new RetryStrategyOptions
                {
                    ShouldHandle = args =>
                        ValueTask.FromResult(ShouldHandle(args.Outcome.Exception, args.Context)),
                    MaxRetryAttempts = cbOptions.MaxRetryAttempts,
                    Delay = TimeSpan.FromMilliseconds(200),
                    BackoffType = DelayBackoffType.Exponential,
                    UseJitter = true,
                });
            }

            pipelineBuilder.AddTimeout(TimeSpan.FromSeconds(cbOptions.TimeoutSeconds));
        });

        services.AddSingleton<IWikiReadPipeline, HybridWikiReadPipeline>();
        services.AddScoped<WikiCacheControlFilter>();

        services.AddRateLimiter(_ => { });
        services.AddOptions<RateLimiterOptions>().Configure<IOptions<RateLimitingOptions>, IOptions<ProxyOptions>>((options, rateLimiting, proxy) =>
        {
            var rateLimitOptions = rateLimiting.Value;
            var proxyOptions = proxy.Value;

            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            options.OnRejected = async (context, cancellationToken) =>
            {
                var retryAfterSeconds = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
                    ? Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))
                    : 1;

                context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                context.HttpContext.Response.Headers.RetryAfter = retryAfterSeconds.ToString(CultureInfo.InvariantCulture);

                var problemDetailsService = context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>();
                await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
                {
                    HttpContext = context.HttpContext,
                    ProblemDetails = new ProblemDetails
                    {
                        Status = StatusCodes.Status429TooManyRequests,
                        Title = "Too Many Requests",
                        Detail = "Rate limit exceeded. Please retry later.",
                    },
                });
            };

            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
            {
                if (!rateLimitOptions.Enabled)
                {
                    return RateLimitPartition.GetNoLimiter("disabled");
                }

                // [DisableRateLimiting] only skips endpoint policies, not GlobalLimiter — bypass probes explicitly.
                if (IsOperationalEndpoint(httpContext.Request.Path))
                {
                    return RateLimitPartition.GetNoLimiter("operational");
                }

                return RateLimitPartition.GetConcurrencyLimiter("global-bulkhead", _ => new ConcurrencyLimiterOptions
                {
                    PermitLimit = rateLimitOptions.GlobalConcurrencyLimit,
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                    QueueLimit = rateLimitOptions.QueueLimit,
                });
            });

            options.AddPolicy(ResiliencePolicies.WikiBoot, httpContext =>
                CreateSlidingWindowPartition(httpContext, proxyOptions, rateLimitOptions, rateLimitOptions.WikiBoot));

            options.AddPolicy(ResiliencePolicies.WikiDetails, httpContext =>
                CreateSlidingWindowPartition(httpContext, proxyOptions, rateLimitOptions, rateLimitOptions.WikiDetails));
        });

        return services;
    }

    public static WebApplication UseApiResilience(this WebApplication app)
    {
        app.UseRateLimiter();
        app.UseMiddleware<WikiCacheInvalidationMiddleware>();
        return app;
    }

    // A command torn down by the caller's own cancellation can surface as a connection error, and that
    // says nothing about the database.
    private static bool ShouldHandle(Exception? exception, ResilienceContext context) =>
        exception is not null &&
        !context.CancellationToken.IsCancellationRequested &&
        IsTransientDbFailure(exception);

    public static bool IsTransientDbFailure(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is NotFoundException or ConflictException or OperationCanceledException)
            {
                return false;
            }

            if (current is PostgresException pgEx)
            {
                if (pgEx.IsTransient)
                {
                    return true;
                }

                if (pgEx.SqlState is not null &&
                    (pgEx.SqlState.StartsWith("08", StringComparison.Ordinal) ||
                     pgEx.SqlState.StartsWith("53", StringComparison.Ordinal) ||
                     pgEx.SqlState.StartsWith("57", StringComparison.Ordinal)))
                {
                    return true;
                }

                return false;
            }

            if (current is NpgsqlException or TimeoutRejectedException or TimeoutException or SocketException or IOException or EndOfStreamException)
            {
                return true;
            }
        }

        return false;
    }

    // Who the rate limit counts against.
    public static string GetClientIp(HttpContext httpContext, ProxyOptions proxyOptions)
    {
        if (proxyOptions.TrustForwardedHeaders &&
            !string.IsNullOrWhiteSpace(proxyOptions.ClientIpHeader) &&
            httpContext.Request.Headers.TryGetValue(proxyOptions.ClientIpHeader, out var values) &&
            values.Count == 1 &&
            IPAddress.TryParse(values[0]?.Trim(), out var fromHeader))
        {
            return NormalizeIp(fromHeader);
        }

        return httpContext.Connection.RemoteIpAddress is { } remote ? NormalizeIp(remote) : "unknown";
    }

    // An IPv6 customer gets a whole /64 and can use a new address on every request, so the /64 counts as one caller.
    private static string NormalizeIp(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            return address.MapToIPv4().ToString();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return $"{new IPAddress(bytes)}/64";
    }

    private static RateLimitPartition<string> CreateSlidingWindowPartition(
        HttpContext httpContext,
        ProxyOptions proxyOptions,
        RateLimitingOptions rootOptions,
        SlidingWindowPolicyOptions policyOptions)
    {
        if (!rootOptions.Enabled)
        {
            return RateLimitPartition.GetNoLimiter("disabled");
        }

        return RateLimitPartition.GetSlidingWindowLimiter(GetClientIp(httpContext, proxyOptions), _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = policyOptions.PermitLimit,
            Window = TimeSpan.FromSeconds(policyOptions.WindowSeconds),
            SegmentsPerWindow = policyOptions.SegmentsPerWindow,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = rootOptions.QueueLimit,
            AutoReplenishment = true,
        });
    }

    private static bool IsOperationalEndpoint(PathString path) =>
        path.Equals(HealthPath, StringComparison.OrdinalIgnoreCase) ||
        path.Equals(ReadyPath, StringComparison.OrdinalIgnoreCase) ||
        path.Equals(VersionPath, StringComparison.OrdinalIgnoreCase);
}
