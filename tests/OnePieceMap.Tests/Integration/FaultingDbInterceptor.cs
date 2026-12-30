using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace OnePieceMap.Tests.Integration;

// Counts the queries, and makes them fail or hang on request.
internal sealed class FaultingDbInterceptor : DbCommandInterceptor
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
