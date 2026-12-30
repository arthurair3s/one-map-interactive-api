namespace OnePieceMap.Application.Common.Resilience;

public interface IWikiReadPipeline
{
    ValueTask<T> ExecuteAsync<T>(
        string cacheKey,
        string[] tags,
        Func<CancellationToken, ValueTask<T>> factory,
        CancellationToken ct = default);

    ValueTask InvalidateByTagAsync(string tag, CancellationToken ct = default);
}

public sealed class DirectWikiReadPipeline : IWikiReadPipeline
{
    public static readonly DirectWikiReadPipeline Instance = new();

    public ValueTask<T> ExecuteAsync<T>(
        string cacheKey,
        string[] tags,
        Func<CancellationToken, ValueTask<T>> factory,
        CancellationToken ct = default)
        => factory(ct);

    public ValueTask InvalidateByTagAsync(string tag, CancellationToken ct = default)
        => ValueTask.CompletedTask;
}
