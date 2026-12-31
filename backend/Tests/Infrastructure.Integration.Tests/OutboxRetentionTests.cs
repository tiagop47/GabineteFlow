using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class OutboxRetentionTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly DateTimeOffset Now = new(2031, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private OutboxRetention Service(int days)
    {
        var clock = new Mock<TimeProvider>();
        clock.Setup(x => x.GetUtcNow()).Returns(Now);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?> { ["Retention:OutboxDays"] = days.ToString() }
            )
            .Build();
        return new OutboxRetention(
            fixture.Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            config,
            clock.Object,
            NullLogger<OutboxRetention>.Instance
        );
    }

    [PostgresTheory]
    [InlineData(0)]
    [InlineData(180)]
    [InlineData(400)]
    public async Task Purge_respects_outbox_and_annual_deduplication_windows_and_batch_limit(int days)
    {
        var organization = Guid.NewGuid();
        var cutoff = Now.AddDays(-Math.Max(days, 370));
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        // Technical fixtures only; distinct synthetic HMAC values avoid recipient cooldown conflicts.
        for (var i = 0; i < 5001; i++)
        {
            AddReservation(db, organization, "sms", cutoff.AddDays(-1));
        }

        var boundary = await Reserve(db, organization, "sms", cutoff);
        var recent = await Reserve(db, organization, "sms", Now.AddDays(-2));
        var blocked = await Reserve(db, organization, "sms", cutoff.AddDays(-1), Now.AddMinutes(1));
        await Service(days).RunOnceAsync(default);
        var remaining = await db.Set<CommunicationReservation>()
            .AsNoTracking()
            .Where(x => x.OrganizationId == organization)
            .Select(x => x.Id)
            .ToListAsync();
        Assert.Equal(3, remaining.Count);
        Assert.Contains(boundary, remaining);
        Assert.Contains(recent, remaining);
        Assert.Contains(blocked, remaining);
    }

    [PostgresTheory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    public async Task Unfinished_messages_preserve_reservations_without_blocking_other_companies_or_channels(
        int state
    )
    {
        var status = (OutboxMessageStatus)state;
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var organization = Guid.NewGuid();
        var other = Guid.NewGuid();
        var clinic = new Clinic(Guid.NewGuid(), "Retention fixture");
        db.Clinics.Add(clinic);
        db.ClinicOrganizations.Add(new ClinicOrganization(clinic.Id, organization));
        await db.SaveChangesAsync();
        var message = OutboxMessage.Create(
            clinic.Id,
            organization,
            "sms",
            "+351900000000",
            null,
            null,
            "Fixture only",
            Guid.NewGuid().ToString(),
            createdAt: Now.AddDays(-500)
        );
        if (status == OutboxMessageStatus.Processing)
        {
            message.MarkProcessing();
        }

        if (status == OutboxMessageStatus.Unknown)
        {
            message.MarkUnknown("Fixture timeout");
        }

        db.Set<OutboxMessage>().Add(message);
        await db.SaveChangesAsync();
        var kept = await Reserve(db, organization, "sms", Now.AddDays(-450));
        var otherChannel = await Reserve(db, organization, "email", Now.AddDays(-450));
        var otherCompany = await Reserve(db, other, "sms", Now.AddDays(-450));
        await Service(180).RunOnceAsync(default);
        Assert.True(await db.Set<CommunicationReservation>().AnyAsync(x => x.Id == kept));
        Assert.False(await db.Set<CommunicationReservation>().AnyAsync(x => x.Id == otherChannel));
        Assert.False(await db.Set<CommunicationReservation>().AnyAsync(x => x.Id == otherCompany));
        db.ChangeTracker.Clear();
        var persisted = await db.Set<OutboxMessage>().SingleAsync(x => x.Id == message.Id);
        Assert.Equal(status, persisted.Status);
        persisted.MarkRejected("Fixture resolved without sending");
        await db.SaveChangesAsync();
        await Service(180).RunOnceAsync(default);
        Assert.False(await db.Set<CommunicationReservation>().AnyAsync(x => x.Id == kept));
    }

    [PostgresTheory]
    [InlineData("general", 181, true)]
    [InlineData("general", 179, false)]
    [InlineData("birthday", 200, false)]
    [InlineData("birthday", 371, true)]
    public async Task Sms_closed_by_the_operator_loses_personal_data_after_the_retention_window(
        string messageType,
        int ageDays,
        bool erased
    )
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var organization = Guid.NewGuid();
        var message = await StoreUnknown(db, organization, messageType, Now.AddDays(-ageDays));
        await CloseWithoutResend(db, organization, message);

        await Service(180).RunOnceAsync(default);

        var stored = await db.Set<OutboxMessage>().AsNoTracking().SingleAsync(x => x.Id == message);
        Assert.Equal(OutboxMessageStatus.Unknown, stored.Status);
        Assert.Equal(Now, stored.OperatorClosedAt);
        Assert.Equal("fixture-reference", stored.ExternalMessageId);
        Assert.Equal(erased ? ErasedRecipient.Prefix : "+351900000000", stored.Recipient);
        Assert.Equal(erased ? null : "Fixture name", stored.RecipientName);
        Assert.Equal(erased ? "" : "Fixture only", stored.Content);
        Assert.Equal(erased ? null : "Fixture timeout", stored.LastError);
    }

    [PostgresFact]
    public async Task Sms_closed_by_the_operator_no_longer_holds_later_reservations()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var organization = Guid.NewGuid();
        var message = await StoreUnknown(db, organization, "general", Now.AddDays(-500));
        var reservation = await Reserve(db, organization, "sms", Now.AddDays(-450));
        await CloseWithoutResend(db, organization, message);

        await Service(180).RunOnceAsync(default);

        Assert.False(await db.Set<CommunicationReservation>().AnyAsync(x => x.Id == reservation));
    }

    [PostgresFact]
    public async Task Accepted_sms_awaiting_wallet_settlement_survives_retention()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var organization = Guid.NewGuid();
        var clinic = new Clinic(Guid.NewGuid(), "Retention fixture");
        db.Clinics.Add(clinic);
        db.ClinicOrganizations.Add(new ClinicOrganization(clinic.Id, organization));
        var kept = OutboxMessage.Create(
            clinic.Id,
            organization,
            "sms",
            "+351900000000",
            null,
            null,
            "Fixture only",
            Guid.NewGuid().ToString(),
            createdAt: Now.AddDays(-500)
        );
        kept.MarkAccepted("fixture-reference", Now.AddDays(-500), creditsSpent: 1);
        var unreserved = OutboxMessage.Create(
            clinic.Id,
            organization,
            "sms",
            "+351900000001",
            null,
            null,
            "Fixture only",
            Guid.NewGuid().ToString(),
            createdAt: Now.AddDays(-500)
        );
        unreserved.MarkAccepted("fixture-reference-2", Now.AddDays(-500));
        db.Set<OutboxMessage>().Add(kept);
        db.Set<OutboxMessage>().Add(unreserved);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO communications.sms_ledger
                ("Id", "OrganizationId", "Amount", "Kind", "Reason", "MessageId", "ActorId", "BalanceAfter", "At")
            VALUES ({Guid.NewGuid()}, {organization}, {-1}, {"Reserve"}, {"reserva de teste"}, {kept.Id}, {"teste"}, {0}, {Now})
            """
        );

        await Service(180).RunOnceAsync(default);

        Assert.True(await db.Set<OutboxMessage>().AnyAsync(x => x.Id == kept.Id));
        Assert.False(await db.Set<OutboxMessage>().AnyAsync(x => x.Id == unreserved.Id));
        var stored = await db.Set<OutboxMessage>().AsNoTracking().SingleAsync(x => x.Id == kept.Id);
        Assert.Equal(ErasedRecipient.Prefix, stored.Recipient);
        Assert.Empty(stored.Content);
        Assert.Equal(1, stored.CreditsSpent);
    }

    private static async Task<Guid> StoreUnknown(
        ApplicationDbContext db,
        Guid organization,
        string messageType,
        DateTimeOffset createdAt
    )
    {
        var clinic = new Clinic(Guid.NewGuid(), "Retention fixture");
        db.Clinics.Add(clinic);
        db.ClinicOrganizations.Add(new ClinicOrganization(clinic.Id, organization));
        var message = OutboxMessage.Create(
            clinic.Id,
            organization,
            "sms",
            "+351900000000",
            "Fixture name",
            null,
            "Fixture only",
            Guid.NewGuid().ToString(),
            messageType,
            createdAt: createdAt
        );
        message.MarkUnknown("Fixture timeout");
        db.Set<OutboxMessage>().Add(message).Property(x => x.ExternalMessageId).CurrentValue =
            "fixture-reference";
        await db.SaveChangesAsync();
        return message.Id;
    }

    private static async Task CloseWithoutResend(ApplicationDbContext db, Guid organization, Guid message)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        await SmsOperatorDisposition.CloseUnknownWithoutResendAsync(
            db,
            organization,
            Now,
            [message],
            default
        );
        await transaction.CommitAsync();
    }

    private static async Task<Guid> Reserve(
        ApplicationDbContext db,
        Guid organization,
        string channel,
        DateTimeOffset at,
        DateTimeOffset? until = null
    )
    {
        var reservation = AddReservation(db, organization, channel, at, until);
        await db.SaveChangesAsync();
        return reservation.Id;
    }

    private static CommunicationReservation AddReservation(
        ApplicationDbContext db,
        Guid organization,
        string channel,
        DateTimeOffset at,
        DateTimeOffset? until = null
    )
    {
        var entry = db.Entry(new CommunicationReservation());
        var key = Guid.NewGuid().ToString("N");
        entry.Property(x => x.Id).CurrentValue = Guid.NewGuid();
        entry.Property(x => x.OrganizationId).CurrentValue = organization;
        entry.Property(x => x.Channel).CurrentValue = channel;
        entry.Property(x => x.RecipientKey).CurrentValue = key;
        entry.Property(x => x.EventKey).CurrentValue = key;
        entry.Property(x => x.ReservedAt).CurrentValue = at;
        entry.Property(x => x.BlockedUntil).CurrentValue = until ?? at.AddSeconds(60);
        entry.State = EntityState.Added;
        return entry.Entity;
    }
}
