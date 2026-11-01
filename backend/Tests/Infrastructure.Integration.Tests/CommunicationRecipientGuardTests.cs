using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Communications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class CommunicationRecipientGuardTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private DbContextOptions<AdminDbContext> Options =>
        new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options;

    private NpgsqlDataSource? source;

    // The module's ledger connections: autocommit, outside any caller transaction.
    private RecipientGuard Guard() =>
        new(
            source ??= NpgsqlDataSource.Create(fixture.Connection),
            new ConfigurationBuilder()
                .AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["Communications:RecipientHashKey"] =
                            "test-only-stable-hmac-key-at-least-32-characters",
                    }
                )
                .Build()
        );

    private async Task<Guid> Organization()
    {
        await using var db = new AdminDbContext(Options);
        await db.Database.MigrateAsync();
        var org = new Organization(
            Guid.NewGuid(),
            "Communication safety test",
            null,
            null,
            DateTimeOffset.UtcNow
        );
        db.Organizations.Add(org);
        await db.SaveChangesAsync();
        return org.Id;
    }

    [PostgresFact]
    public async Task Parallel_instances_allow_only_one_reservation_for_same_number_even_with_different_events()
    {
        var org = await Organization();
        var attempts = await Task.WhenAll(
            Enumerable
                .Range(0, 20)
                .Select(i =>
                    Guard()
                        .TryReserveAsync(
                            org,
                            "sms",
                            i % 2 == 0 ? "+351 912-345-678" : "00351912345678",
                            $"event-{i}",
                            null,
                            default
                        )
                )
        );
        Assert.Single(attempts, accepted => accepted);
        // Recreating the guard (no in-memory state) cannot bypass a committed reservation.
        Assert.False(
            await Guard().TryReserveAsync(org, "sms", "+351912345678", "another-event", null, default)
        );
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GabineteFlow.Infrastructure.ApplicationDbContext>();
        var row = await db.Set<CommunicationReservation>().SingleAsync(x => x.OrganizationId == org);
        Assert.Equal(TimeSpan.FromSeconds(60), row.BlockedUntil - row.ReservedAt);
        Assert.DoesNotContain("912345678", row.RecipientKey);
    }

    [PostgresFact]
    public async Task Same_client_with_changed_contact_is_blocked_and_other_companies_and_channels_are_isolated()
    {
        var org = await Organization();
        var other = await Organization();
        Assert.True(
            await Guard()
                .TryReserveAsync(org, "email", "Client@Example.invalid", "event-1", "client-1", default)
        );
        Assert.False(
            await Guard()
                .TryReserveAsync(org, "email", "other@example.invalid", "event-2", "client-1", default)
        );
        Assert.False(
            await Guard()
                .TryReserveAsync(org, "email", "client@example.invalid", "event-3", "client-2", default)
        );
        Assert.True(
            await Guard()
                .TryReserveAsync(other, "email", "client@example.invalid", "event-1", "client-1", default)
        );
        Assert.True(
            await Guard().TryReserveAsync(org, "sms", "+351912345678", "event-1", "client-1", default)
        );
    }

    [PostgresFact]
    public async Task Caller_rollback_cannot_undo_reservation_and_permit_another_attempt()
    {
        var org = await Organization();
        await using var caller = new AdminDbContext(Options);
        await using (var transaction = await caller.Database.BeginTransactionAsync())
        {
            Assert.True(await Guard().TryReserveAsync(org, "sms", "+351912345678", "event", null, default));
            await transaction.RollbackAsync();
        }
        Assert.False(await Guard().TryReserveAsync(org, "sms", "+351912345678", "event", null, default));
        Assert.False(await Guard().TryReserveAsync(org, "sms", "+351912345678", "new-event", null, default));
    }

    [PostgresFact]
    public async Task Cooldown_expiry_allows_new_event_but_never_replays_old_event()
    {
        var org = await Organization();
        Assert.True(await Guard().TryReserveAsync(org, "sms", "+351912345678", "event-1", "client", default));
        await using var db = new AdminDbContext(Options);
        // Simulate passage of time without sleeping or changing the production clock.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE communications.communication_reservations
            SET "ReservedAt" = "ReservedAt" - interval '2 minutes',
                "BlockedUntil" = "BlockedUntil" - interval '2 minutes'
            WHERE "OrganizationId" = {org}
            """
        );
        Assert.False(
            await Guard().TryReserveAsync(org, "sms", "+351912345678", "event-1", "client", default)
        );
        Assert.False(
            await Guard().TryReserveAsync(org, "sms", "+351923456789", "event-1", "client", default)
        );
        Assert.True(await Guard().TryReserveAsync(org, "sms", "+351912345678", "event-2", "client", default));
    }
}
