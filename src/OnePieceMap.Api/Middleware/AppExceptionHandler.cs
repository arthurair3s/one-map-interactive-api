using System.Globalization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using OnePieceMap.Api.Resilience;
using OnePieceMap.Application.Common.Exceptions;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace OnePieceMap.Api.Middleware;

public class AppExceptionHandler(
    IProblemDetailsService problemDetailsService,
    IOptions<CircuitBreakerOptions> circuitBreakerOptions) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var (statusCode, title, detail) = exception switch
        {
            NotFoundException => (StatusCodes.Status404NotFound, "Not Found", exception.Message),
            ConflictException => (StatusCodes.Status409Conflict, "Conflict", exception.Message),
            BrokenCircuitException => (
                StatusCodes.Status503ServiceUnavailable,
                "Service Unavailable",
                "Database is temporarily unavailable. Please retry later."),
            TimeoutRejectedException => (
                StatusCodes.Status504GatewayTimeout,
                "Gateway Timeout",
                "The database request timed out."),
            // What Kestrel refuses while the body is being read, like one over the size limit (413).
            BadHttpRequestException badRequest => (
                badRequest.StatusCode,
                ReasonPhrases.GetReasonPhrase(badRequest.StatusCode),
                "The request could not be read."),
            _ => (0, string.Empty, string.Empty)
        };

        if (statusCode == 0)
        {
            return false;
        }

        if (exception is BrokenCircuitException)
        {
            var breakDuration = Math.Max(1, circuitBreakerOptions.Value.BreakDurationSeconds);
            httpContext.Response.Headers.RetryAfter = breakDuration.ToString(CultureInfo.InvariantCulture);
        }

        httpContext.Response.StatusCode = statusCode;

        // The answer is this status even when there's no body to go with it: ProblemDetails can't be written for an
        // "Accept: text/html", and returning false would hand the exception over to the developer page.
        await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = statusCode,
                Title = title,
                Detail = detail
            }
        });

        return true;
    }
}
