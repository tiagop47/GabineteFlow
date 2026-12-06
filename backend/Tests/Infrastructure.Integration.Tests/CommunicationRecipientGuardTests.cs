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
    [PostgresFact]
    public async Task Communications_reservation_uses_the_latest_recipient_or_client_interval()
    {
        var org = await Organization();
        const string phone = "+351912345678";
        var guard = Guard();
        Assert.True(await guard.TryReserveAsync(org, "sms", phone, "first", "client-1", default));
        Assert.True(await guard.TryReserveAsync(org, "sms", "+351923456789", "second", "client-2", default));
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GabineteFlow.Infrastructure.ApplicationDbContext>();
        await db.Set<CommunicationReservation>()
            .Where(x => x.OrganizationId == org)
            .OrderBy(x => x.ReservedAt)
            .Take(1)
            .ExecuteUpdateAsync(set =>
                set.SetProperty(x => x.ReservedAt, x => x.ReservedAt.AddSeconds(-30))
                    .SetProperty(x => x.BlockedUntil, x => x.BlockedUntil.AddSeconds(-30))
            );
        var blocked = await guard.ReserveAsync(org, "sms", phone, "third", "client-2", default);
        Assert.False(blocked.Acquired);
        Assert.InRange(blocked.IntervalRemaining!.Value, TimeSpan.FromSeconds(55), TimeSpan.FromSeconds(60));
    }

    [PostgresFact]
    public async Task Communications_reservation_serializes_the_same_event_across_different_contacts_and_clients()
    {
        var org = await Organization();
        var attempts = await Task.WhenAll(
            Guard().ReserveAsync(org, "sms", "+351912345678", "same", "client-1", default),
            Guard().ReserveAsync(org, "sms", "+351923456789", "same", "client-2", default)
        );
        Assert.Single(attempts, x => x.Acquired);
        Assert.Null(Assert.Single(attempts, x => !x.Acquired).IntervalRemaining);
    }

    private DbContextOptions<AdminDbContext> Options =>
        new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options;

    private NpgsqlDataSource? source;

    // The guard owns its transaction, independently of the caller.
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

    [PostgresFact]
    public async Task Legacy_reservation_fallback_never_releases_another_messages_reservation_or_blocks_fresh_dedup()
    {
        var guard = Guard();
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GabineteFlow.Infrastructure.ApplicationDbContext>();
        var org = await db.ClinicOrganizations.Select(x => x.OrganizationId).FirstAsync();

        // A fresh message (AttemptCount == 0) must never release an existing random-Id reservation for the same event.
        var eventKey = "legacy-event-" + Guid.NewGuid().ToString("N");
        Assert.True(await guard.TryReserveAsync(org, "sms", "+351912345670", eventKey, "client-a", default));
        var fresh = OutboxMessage.Create(
            fixture.ClinicId,
            org,
            "sms",
            "+351912345670",
            null,
            null,
            "Teste",
            eventKey
        );
        var freshResult = await guard.ReserveMessageAsync(fresh, "client-a", default);
        Assert.False(freshResult.Acquired);

        // A retry (AttemptCount > 0) must never release a reservation whose Id belongs to another outbox message.
        var owner = OutboxMessage.Create(
            fixture.ClinicId,
            org,
            "sms",
            "+351912345671",
            null,
            null,
            "Dono",
            "owner-event-" + Guid.NewGuid().ToString("N")
        );
        db.Add(owner);
        await db.SaveChangesAsync();

        var stolenEvent = "shared-event-" + Guid.NewGuid().ToString("N");
        Assert.True(
            await guard.TryReserveAsync(org, "sms", "+351912345671", stolenEvent, "client-b", default)
        );
        var updated = await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE communications.communication_reservations
            SET "Id" = {owner.Id}
            WHERE "OrganizationId" = {org}
              AND "Id" = (
                  SELECT "Id" FROM communications.communication_reservations
                  WHERE "OrganizationId" = {org}
                  ORDER BY "ReservedAt" DESC LIMIT 1
              )
            """
        );
        Assert.Equal(1, updated);

        var intruder = OutboxMessage.Create(
            fixture.ClinicId,
            org,
            "sms",
            "+351912345671",
            null,
            null,
            "Intruso",
            stolenEvent
        );
        intruder.MarkFailed("retry", DateTimeOffset.UtcNow);
        var intruderResult = await guard.ReserveMessageAsync(intruder, "client-b", default);
        Assert.False(intruderResult.Acquired);
    }
}
