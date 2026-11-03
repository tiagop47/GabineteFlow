using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

/// <summary>The LINQ row locks must really lock: a query that only looked right would reopen races.</summary>
public sealed class PostgresLocksTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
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
