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

    private const string ForUpdateTagLine = "-- " + ForUpdateTag;

    private const string SkipLockedTagLine = "-- " + SkipLockedTag;

    private const string ForShareTagLine = "-- " + ForShareTag;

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

        private enum RowLockKind
        {
            None,
            Update,
            UpdateSkipLocked,
            Share,
        }

        private static RowLockKind ReadLockTag(string sql)
        {
            // EF writes each query tag as a leading "-- tag" line.
            var newline = sql.IndexOf('\n');
            if (newline < 0)
            {
                return RowLockKind.None;
            }

            var lineEnd = newline > 0 && sql[newline - 1] == '\r' ? newline - 1 : newline;
            return sql.AsSpan(0, lineEnd) switch
            {
                ForUpdateTagLine => RowLockKind.Update,
                SkipLockedTagLine => RowLockKind.UpdateSkipLocked,
                ForShareTagLine => RowLockKind.Share,
                _ => RowLockKind.None,
            };
        }

        private static void Apply(DbCommand command)
        {
            var text = command.CommandText;
            var kind = ReadLockTag(text);
            if (kind == RowLockKind.None)
            {
                return;
            }

            var clause = kind switch
            {
                RowLockKind.Update => "FOR UPDATE",
                RowLockKind.UpdateSkipLocked => "FOR UPDATE SKIP LOCKED",
                RowLockKind.Share => "FOR SHARE",
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            };

            // PostgreSQL requires the lock after LIMIT. Only the fixed grammar above is appended.
            command.CommandText = text.TrimEnd().TrimEnd(';') + "\n" + clause;
        }
    }
}
