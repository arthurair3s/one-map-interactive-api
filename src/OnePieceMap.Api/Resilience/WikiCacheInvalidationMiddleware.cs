using OnePieceMap.Application.Common.Resilience;

namespace OnePieceMap.Api.Resilience;

// Invalidates all cached wiki reads whenever a write endpoint succeeds (2xx),
// so CRUD mutations when Api:WritesEnabled=true never leave stale wiki entries behind.
public sealed class WikiCacheInvalidationMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IWikiReadPipeline pipeline)
    {
        if (IsWriteMethod(context.Request.Method))
        {
            context.Response.OnStarting(async () =>
            {
                if (context.Response.StatusCode is >= 200 and < 300)
                {
                    await pipeline.InvalidateByTagAsync(ResiliencePolicies.WikiCacheTag, CancellationToken.None);
                }
            });
        }

        await next(context);
    }

    private static bool IsWriteMethod(string method) =>
        HttpMethods.IsPost(method) ||
        HttpMethods.IsPut(method) ||
        HttpMethods.IsPatch(method) ||
        HttpMethods.IsDelete(method);
}
