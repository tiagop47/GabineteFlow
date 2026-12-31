using System.Data.Common;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using GabineteFlow.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

/// <summary>The LINQ row locks must really lock: a query that only looked right would reopen races.</summary>
public sealed class PostgresLocksTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresTheory]
    [InlineData("", null, true)]
    [InlineData("", "gf:query-for-update", true)]
    [InlineData("", "gf:for-update-preview", true)]
    [InlineData("", "gf:for-update-skip-locked-preview", true)]
    [InlineData("", "gf:for-share-preview", true)]
    [InlineData("FOR UPDATE", "gf:for-update", false)]
    [InlineData("FOR UPDATE SKIP LOCKED", "gf:for-update-skip-locked", true)]
    [InlineData("FOR SHARE", "gf:for-share", true)]
    public async Task Rows_use_bound_parameters_and_the_current_transaction(
        string clause,
        string? tag,
        bool asyncRead
    )
    {
        var capture = new ReadCommandCapture();
        await using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(fixture.Connection)
                .AddInterceptors(capture)
                .Options
        );
        await using var transaction = await db.Database.BeginTransactionAsync();
        const string prefix = "locks-test:";
        var actor = prefix + "O'Brien";
        var query = db.AuditEntries.AsNoTracking().Where(entry => entry.ActorId == actor).Take(1);
        query = clause switch
        {
            "FOR UPDATE" => query.ForUpdate(),
            "FOR UPDATE SKIP LOCKED" => query.ForUpdateSkipLocked(),
            "FOR SHARE" => query.ForShare(),
            _ => tag is null ? query : query.TagWith(tag),
        };

        Assert.Empty(asyncRead ? await query.ToListAsync() : query.ToList());

        if (tag is not null)
        {
            using var sql = new StringReader(capture.Sql);
            Assert.Equal($"-- {tag}", sql.ReadLine());
        }

        Assert.Contains("LIMIT ", capture.Sql);
        Assert.DoesNotContain(actor, capture.Sql);
        Assert.Contains(
            capture.Parameters,
            parameter =>
                Equals(parameter.Value, actor)
                && capture.Sql.Contains(parameter.Name, StringComparison.Ordinal)
        );
        Assert.Same(transaction.GetDbTransaction(), capture.Transaction);
        if (clause.Length == 0)
        {
            Assert.DoesNotContain("FOR UPDATE", capture.Sql);
            Assert.DoesNotContain("FOR SHARE", capture.Sql);
        }
        else
        {
            Assert.EndsWith("\n" + clause, capture.Sql);
        }
    }

    private sealed class ReadCommandCapture : DbCommandInterceptor
    {
        public string Sql { get; private set; } = "";
        public (string Name, object? Value)[] Parameters { get; private set; } = [];
        public DbTransaction? Transaction { get; private set; }

        public override DbDataReader ReaderExecuted(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result
        )
        {
            Sql = command.CommandText;
            Parameters = command
                .Parameters.Cast<DbParameter>()
                .Select(parameter => (parameter.ParameterName, parameter.Value))
                .ToArray();
            Transaction = command.Transaction;
            return result;
        }

        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result,
            CancellationToken cancellationToken = default
        )
        {
            return ValueTask.FromResult(ReaderExecuted(command, eventData, result));
        }
    }

    [PostgresFact]
    public async Task ForUpdate_holds_the_rows_and_skip_locked_passes_them_by()
    {
        var actor = $"locks-test:{Guid.NewGuid()}";
        await using var setupScope = fixture.Factory.Services.CreateAsyncScope();
        var setup = setupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var clinic = await setup.Clinics.Select(x => x.Id).FirstAsync();
        setup.AuditEntries.Add(
            new AuditEntry(clinic, actor, "Locks.Test", Guid.NewGuid(), DateTimeOffset.UtcNow)
        );
        await setup.SaveChangesAsync();

        await using var holderScope = fixture.Factory.Services.CreateAsyncScope();
        var holder = holderScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var held = await holder.Database.BeginTransactionAsync();
        var locked = await holder.AuditEntries.Where(x => x.ActorId == actor).ForUpdate().ToListAsync();
        Assert.Single(locked);

        await using var otherScope = fixture.Factory.Services.CreateAsyncScope();
        var other = otherScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using (var tx = await other.Database.BeginTransactionAsync())
        {
            Assert.Empty(
                await other.AuditEntries.Where(x => x.ActorId == actor).ForUpdateSkipLocked().ToListAsync()
            );
            await tx.RollbackAsync();
        }

        await using (var tx = await other.Database.BeginTransactionAsync())
        {
            await other.Database.LockTimeoutAsync(TimeSpan.FromMilliseconds(200), default);
            // EF's retrying strategy wraps the lock timeout; the cause is what matters.
            var error = await Assert.ThrowsAnyAsync<Exception>(() =>
                other.AuditEntries.Where(x => x.ActorId == actor).ForUpdate().SingleAsync()
            );
            Assert.Equal(
                "55P03",
                Assert.IsType<PostgresException>(error as PostgresException ?? error.InnerException).SqlState
            );
            await tx.RollbackAsync();
        }

        // A plain read is not affected by the tags of other queries.
        Assert.Single(await other.AuditEntries.AsNoTracking().Where(x => x.ActorId == actor).ToListAsync());
        await held.RollbackAsync();
    }

    [PostgresFact]
    public async Task Advisory_lock_blocks_the_same_key_only()
    {
        await using var holderScope = fixture.Factory.Services.CreateAsyncScope();
        var holder = holderScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var held = await holder.Database.BeginTransactionAsync();
        var key = $"locks-test:{Guid.NewGuid()}";
        await holder.Database.AdvisoryLockAsync(key, default);

        await using var otherScope = fixture.Factory.Services.CreateAsyncScope();
        var other = otherScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using (var tx = await other.Database.BeginTransactionAsync())
        {
            await other.Database.LockTimeoutAsync(TimeSpan.FromMilliseconds(200), default);
            await other.Database.AdvisoryLockAsync(key + ":other", default);
            var error = await Assert.ThrowsAsync<PostgresException>(() =>
                other.Database.AdvisoryLockAsync(key, default)
            );
            Assert.Equal("55P03", error.SqlState);
            await tx.RollbackAsync();
        }

        await held.RollbackAsync();
    }
}

public sealed class PostgresLockCommandTests
{
    [Theory]
    [InlineData("-- gf:for-update\n", "", "FOR UPDATE")]
    [InlineData("-- gf:for-update-skip-locked\r\n", ";  \r\n", "FOR UPDATE SKIP LOCKED")]
    [InlineData("-- gf:for-share\n-- diagnostic tag; details\n", "  ; \t", "FOR SHARE")]
    [InlineData("-- gf:for-update-preview\n", ";  \n", null)]
    [InlineData("-- gf:for-update-skip-locked-preview\r\n", ";", null)]
    [InlineData("-- gf:for-share-preview\n", ";", null)]
    [InlineData("-- diagnostic tag\r\n-- gf:for-update\r\n", ";", null)]
    [InlineData("-- gf:for-update \n", ";", null)]
    [InlineData("", ";  \n", null)]
    [InlineData("", "", null)]
    public void Reader_interceptor_changes_only_the_sql_of_an_exact_first_tag(
        string tags,
        string ending,
        string? clause
    )
    {
        var options = new DbContextOptionsBuilder().AddRowLocking().Options;
        var interceptors = options.FindExtension<CoreOptionsExtension>()!.Interceptors!;
        var interceptor = Assert.IsType<DbCommandInterceptor>(Assert.Single(interceptors), exactMatch: false);
        using var command = new NpgsqlCommand();
        const string select = "SELECT @value LIMIT 1";
        var original = tags + select + ending;
        command.CommandText = original;
        var parameter = command.Parameters.AddWithValue("value", "O'Brien");

        interceptor.ReaderExecuting(command, null!, default);

        Assert.Equal(clause is null ? original : tags + select + "\n" + clause, command.CommandText);
        Assert.Same(parameter, Assert.Single(command.Parameters.Cast<DbParameter>()));
        Assert.Equal("O'Brien", parameter.Value);
    }

    [Theory]
    [InlineData("-- gf:for-update")]
    [InlineData("-- gf:for-update\r\n")]
    [InlineData("-- gf:for-update\nUPDATE items SET value = @value")]
    [InlineData("-- gf:for-update\nSELECTED @value")]
    [InlineData("-- gf:for-update\nSELECT")]
    [InlineData("-- gf:for-update\nSELECT @value; SELECT @value")]
    [InlineData("-- gf:for-update\nSELECT @value;;")]
    [InlineData("-- gf:for-update\nWITH items AS (SELECT @value) SELECT * FROM items")]
    public void Exact_lock_tag_rejects_statements_outside_supported_select_shape(string original)
    {
        var options = new DbContextOptionsBuilder().AddRowLocking().Options;
        var interceptors = options.FindExtension<CoreOptionsExtension>()!.Interceptors!;
        var interceptor = Assert.IsType<DbCommandInterceptor>(Assert.Single(interceptors), exactMatch: false);
        using var command = new NpgsqlCommand(original);
        var parameter = command.Parameters.AddWithValue("value", "O'Brien");

        Assert.Throws<InvalidOperationException>(() => interceptor.ReaderExecuting(command, null!, default));

        Assert.Equal(original, command.CommandText);
        Assert.Same(parameter, Assert.Single(command.Parameters.Cast<DbParameter>()));
    }
}
