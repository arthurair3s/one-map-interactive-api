using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using OnePieceMap.Api.Middleware;
using OnePieceMap.Api.Resilience;
using OnePieceMap.Application.Common.Exceptions;

namespace OnePieceMap.Tests.Unit;

public class AppExceptionHandlerTests
{
    public static TheoryData<Exception, int> Known => new()
    {
        { new NotFoundException("Not here."), StatusCodes.Status404NotFound },
        { new ConflictException("Taken."), StatusCodes.Status409Conflict },
        { new BadHttpRequestException("Too large.", StatusCodes.Status413PayloadTooLarge), StatusCodes.Status413PayloadTooLarge },
    };

    // Returning false would hand the exception over to the developer page.
    [Theory]
    [MemberData(nameof(Known), DisableDiscoveryEnumeration = true)]
    public async Task TryHandleAsync_KnownError_IsHandledEvenWithoutABody(Exception exception, int expected)
    {
        var context = new DefaultHttpContext();

        Assert.True(await CreateHandler().TryHandleAsync(context, exception, CancellationToken.None));
        Assert.Equal(expected, context.Response.StatusCode);
    }

    [Fact]
    public async Task TryHandleAsync_UnknownError_IsLeftForTheDefault()
        => Assert.False(await CreateHandler().TryHandleAsync(new DefaultHttpContext(), new InvalidOperationException(), CancellationToken.None));

    private static AppExceptionHandler CreateHandler() => new(new NoBody(), Options.Create(new CircuitBreakerOptions()));

    // As ProblemDetails answers to an "Accept: text/html".
    private sealed class NoBody : IProblemDetailsService
    {
        public ValueTask WriteAsync(ProblemDetailsContext context) => throw new InvalidOperationException();

        public ValueTask<bool> TryWriteAsync(ProblemDetailsContext context) => ValueTask.FromResult(false);
    }
}
