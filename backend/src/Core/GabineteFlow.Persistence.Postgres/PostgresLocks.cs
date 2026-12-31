using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace GabineteFlow.Persistence.Postgres;

/// <summary>
///     The few PostgreSQL concurrency primitives EF has no LINQ for. Queries stay in LINQ; only these
///     statements are SQL, and all of them live here. Each lock is released when the transaction ends.
/// </summary>
public static class PostgresLocks
{
    private const string ForUpdateTag = "gf:for-update";
    private const string SkipLockedTag = "gf:for-update-skip-locked";
    private const string ForShareTag = "gf:for-share";

    private const string ForUpdateSkipLockedClause = "\nFOR UPDATE SKIP LOCKED";
    private const string ForShareClause = "\nFOR SHARE";
    private const string ForUpdateClause = "\nFOR UPDATE";

    /// <summary>Serialises work on <paramref name="key" /> across API instances until the transaction ends.</summary>
    public static Task AdvisoryLockAsync(this DatabaseFacade database, string key, CancellationToken ct)
    {
        return database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))",
            ct
        );
    }

    /// <summary>Same lock as the string overload, for keys that were always a fixed number.</summary>
    public static Task AdvisoryLockAsync(this DatabaseFacade database, long key, CancellationToken ct)
    {
        return database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({key})", ct);
    }

    /// <summary>Must be the first statement of the transaction.</summary>
    public static Task ReadOnlyTransactionAsync(this DatabaseFacade database, CancellationToken ct)
    {
        return database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", ct);
    }

    /// <summary>Bounds lock waits in this transaction; a timeout raises SQLSTATE 55P03.</summary>
    public static Task LockTimeoutAsync(this DatabaseFacade database, TimeSpan timeout, CancellationToken ct)
    {
        // set_config(..., true) is SET LOCAL with the value as a parameter.
        return database.ExecuteSqlInterpolatedAsync(
            $"SELECT set_config('lock_timeout', {$"{(int)timeout.TotalMilliseconds}ms"}, true)",
            ct
        );
    }

    /// <summary>Locks the rows read until the transaction ends (<c>SELECT … FOR UPDATE</c>).</summary>
    public static IQueryable<T> ForUpdate<T>(this IQueryable<T> query)
    {
        return query.TagWith(ForUpdateTag);
    }

    /// <summary>Locks the rows read and skips those another transaction holds.</summary>
    public static IQueryable<T> ForUpdateSkipLocked<T>(this IQueryable<T> query)
    {
        return query.TagWith(SkipLockedTag);
    }

    /// <summary>
    ///     Shares the rows read until the transaction ends; conflicts with FOR UPDATE writers
    ///     but not with other FOR SHARE readers.
    /// </summary>
    public static IQueryable<T> ForShare<T>(this IQueryable<T> query)
    {
        return query.TagWith(ForShareTag);
    }

    /// <summary>Registered by every context that uses <see cref="ForUpdate{T}" />.</summary>
    public static DbContextOptionsBuilder AddRowLocking(this DbContextOptionsBuilder options)
    {
        return options.AddInterceptors(RowLockInterceptor.Instance);
    }

    private sealed class RowLockInterceptor : DbCommandInterceptor
    {
        public static readonly RowLockInterceptor Instance = new();

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result
        )
        {
            Apply(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default
        )
        {
            Apply(command);
            return ValueTask.FromResult(result);
        }

        // EF writes tags as leading "-- tag" lines; the lock clause goes after LIMIT, as PostgreSQL requires.
        private static void Apply(DbCommand command)
        {
            var text = command.CommandText;
            if (text.StartsWith($"-- {SkipLockedTag}", StringComparison.Ordinal))
            {
                command.CommandText = text.TrimEnd().TrimEnd(';') + ForUpdateSkipLockedClause;
            }
            else if (text.StartsWith($"-- {ForShareTag}", StringComparison.Ordinal))
            {
                command.CommandText = text.TrimEnd().TrimEnd(';') + ForShareClause;
            }
            else if (text.StartsWith($"-- {ForUpdateTag}", StringComparison.Ordinal))
            {
                command.CommandText = text.TrimEnd().TrimEnd(';') + ForUpdateClause;
            }
        }
    }
}
