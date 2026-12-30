namespace OnePieceMap.Api.Resilience;

public static class ResiliencePolicies
{
    public const string WikiBoot = "wiki-boot";
    public const string WikiDetails = "wiki-details";
    public const string DbReadPipeline = "db-read";
    public const string WikiCacheTag = "wiki";
}

public sealed class ProxyOptions
{
    public const string SectionName = "Proxy";

    public bool TrustForwardedHeaders { get; set; } = true;
    public int ForwardLimit { get; set; } = 1;

    // Header where the proxy puts the caller's address (Railway: X-Real-IP). Only name one that the proxy always
    // overwrites: if it lets the caller's own value through, anybody can pick an address and dodge the rate limit.
    public string? ClientIpHeader { get; set; }
}

public sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    public bool Enabled { get; set; } = true;
    public int GlobalConcurrencyLimit { get; set; } = 50;
    public int QueueLimit { get; set; } = 0;

    public SlidingWindowPolicyOptions WikiBoot { get; set; } = new()
    {
        PermitLimit = 30,
        WindowSeconds = 60,
        SegmentsPerWindow = 6,
    };

    public SlidingWindowPolicyOptions WikiDetails { get; set; } = new()
    {
        PermitLimit = 120,
        WindowSeconds = 60,
        SegmentsPerWindow = 6,
    };
}

public sealed class SlidingWindowPolicyOptions
{
    public int PermitLimit { get; set; }
    public int WindowSeconds { get; set; } = 60;
    public int SegmentsPerWindow { get; set; } = 6;
}

public sealed class CircuitBreakerOptions
{
    public const string SectionName = "CircuitBreaker";

    public int TimeoutSeconds { get; set; } = 5;
    public int MaxRetryAttempts { get; set; } = 1;
    public double FailureRatio { get; set; } = 0.5;
    public int MinimumThroughput { get; set; } = 10;
    public int SamplingDurationSeconds { get; set; } = 30;
    public int BreakDurationSeconds { get; set; } = 15;
}

public sealed class CacheOptions
{
    public const string SectionName = "Cache";

    public bool Enabled { get; set; } = true;
    public int DefaultTtlSeconds { get; set; } = 300;
    public int MaxSizeMegabytes { get; set; } = 64;
    public int HttpMaxAgeSeconds { get; set; } = 300;
    public int HttpStaleWhileRevalidateSeconds { get; set; } = 600;
}
