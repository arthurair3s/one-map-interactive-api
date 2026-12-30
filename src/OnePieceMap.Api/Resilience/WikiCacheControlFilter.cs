using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace OnePieceMap.Api.Resilience;

// Applies Cache-Control to successful 2xx responses on /wiki/* endpoints using CacheOptions.
public sealed class WikiCacheControlFilter(IOptions<CacheOptions> cacheOptions) : IResultFilter
{
    public void OnResultExecuting(ResultExecutingContext context)
    {
        var options = cacheOptions.Value;
        if (!options.Enabled)
        {
            return;
        }

        var statusCode = context.Result switch
        {
            ObjectResult objectResult => objectResult.StatusCode ?? StatusCodes.Status200OK,
            StatusCodeResult statusCodeResult => statusCodeResult.StatusCode,
            _ => context.HttpContext.Response.StatusCode,
        };

        if (statusCode is >= 200 and < 300)
        {
            context.HttpContext.Response.Headers.CacheControl = string.Create(
                CultureInfo.InvariantCulture,
                $"public, max-age={options.HttpMaxAgeSeconds}, stale-while-revalidate={options.HttpStaleWhileRevalidateSeconds}");
        }
    }

    public void OnResultExecuted(ResultExecutedContext context)
    {
    }
}
