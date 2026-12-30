using System.Globalization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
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

        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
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
    }
}
