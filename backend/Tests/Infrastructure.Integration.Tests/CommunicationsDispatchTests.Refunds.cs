using GabineteFlow.Communications;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class CommunicationsDispatchTests
{
    [PostgresFact]
    public async Task A_confirmation_rejected_by_the_allowlist_returns_its_previous_sms_reservation()
    {
        var sms = new FakeSms();
        var (factory, organization, appointment) = await BookedAsync(sms, "+351912000456");
        await using var ownedFactory = factory;
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var message = await db.Set<OutboxMessage>()
            .SingleAsync(x =>
                x.AppointmentId == appointment && x.MessageType == AppointmentNotificationPlanner.Confirmation
            );
        var credits = scope.ServiceProvider.GetRequiredService<ISmsCredits>();
        var originalBalance = await credits.BalanceAsync(organization, default);
        Assert.True(await credits.TryReserveAsync(organization, message.Id, 1, default));
        Assert.Equal(originalBalance - 1, await credits.BalanceAsync(organization, default));
        await ChangePhoneAsync(factory, appointment, "912 000 457");
        await DueAsync(appointment);

        await factory.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default);

        Assert.Empty(sms.Sent);
        Assert.Contains("appointment.confirmation:Failed", await MessagesAsync(appointment));
        Assert.Equal(originalBalance, await credits.BalanceAsync(organization, default));
    }

    [PostgresFact]
    public async Task An_expired_email_never_attempts_an_sms_wallet_refund()
    {
        var credits = new Mock<ISmsCredits>();
        var (factory, organization, _) = await BookedAsync(
            new FakeSms(),
            "+351912000456",
            services =>
            {
                services.RemoveAll<ISmsCredits>();
                services.AddSingleton(credits.Object);
            }
        );
        await using var ownedFactory = factory;
        var now = DateTimeOffset.UtcNow;
        var email = OutboxMessage.Create(
            fixture.ClinicId,
            organization,
            "email",
            "example@example.test",
            null,
            "Teste",
            "Teste",
            Guid.NewGuid().ToString(),
            expiresAt: now
        );
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Add(email);
        await db.SaveChangesAsync();

        await factory.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default);

        await db.Entry(email).ReloadAsync();
        Assert.Equal(OutboxMessageStatus.Failed, email.Status);
        credits.Verify(
            x => x.RefundAsync(It.IsAny<Guid>(), email.Id, It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [PostgresFact]
    public async Task An_accepted_sms_settles_the_reported_charge_once_despite_settlement_failures()
    {
        var inner = new SmsCreditService(Ledger, TimeProvider.System);
        var credits = new FlakySettleCredits(inner, failures: 2);
        var sms = new FakeSms();
        var (factory, organization, appointment) = await BookedAsync(
            sms,
            "+351912000456",
            services =>
            {
                services.RemoveAll<ISmsCredits>();
                services.AddSingleton<ISmsCredits>(credits);
            }
        );
        await using var ownedFactory = factory;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            // Three GSM-7 segments reserve 3 credits; the provider reports charging 1.
            await db.Set<OutboxMessage>()
                .Where(x =>
                    x.AppointmentId == appointment
                    && x.MessageType == AppointmentNotificationPlanner.Confirmation
                )
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.Content, new string('A', 310)));
        }

        var before = await inner.BalanceAsync(organization, default);
        sms.Results.Enqueue(new GatewayResult(DeliveryOutcome.Accepted, "fake-1", CreditsSpent: 1));
        await DueAsync(appointment);
        var worker = factory.Services.GetRequiredService<OutboxProcessor>();

        await worker.ProcessBatchAsync(default);

        // The acceptance and the reported charge are durable even though the settlement failed.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var message = await db.Set<OutboxMessage>()
                .AsNoTracking()
                .SingleAsync(x =>
                    x.AppointmentId == appointment
                    && x.MessageType == AppointmentNotificationPlanner.Confirmation
                );
            Assert.Equal(OutboxMessageStatus.Accepted, message.Status);
            Assert.True(message.CreditsSpent == 1);
        }

        Assert.Single(sms.Sent);
        Assert.Equal(before - 3, await inner.BalanceAsync(organization, default));

        // Each reconciliation retries the settlement without resending; the second failure still loses nothing.
        await worker.ReconcileAsync(default);
        Assert.Equal(before - 3, await inner.BalanceAsync(organization, default));
        await worker.ReconcileAsync(default);

        Assert.Equal(before - 1, await inner.BalanceAsync(organization, default));
        Assert.Single(sms.Sent);
        var ledger = await inner.LedgerAsync(organization, 500, default);
        var messageId = sms.Sent[0].MessageId;
        var settle = Assert.Single(
            ledger,
            x => x.Kind == SmsLedgerKind.Settle && x.MessageId == messageId
        );
        Assert.Equal(2, settle.Amount);

        // A further reconciliation is a no-op: the settlement is idempotent.
        await worker.ReconcileAsync(default);
        Assert.Equal(before - 1, await inner.BalanceAsync(organization, default));
        Assert.Equal(
            1,
            (await inner.LedgerAsync(organization, 500, default))
                .Count(x => x.Kind == SmsLedgerKind.Settle && x.MessageId == messageId)
        );
    }

    /// <summary>Delegates every wallet operation to the real service but fails the first settlements.</summary>
    private sealed class FlakySettleCredits(ISmsCredits inner, int failures) : ISmsCredits
    {
        private int remaining = failures;

        public Task<bool> TryReserveAsync(
            Guid organizationId,
            Guid messageId,
            int credits,
            CancellationToken ct
        )
        {
            return inner.TryReserveAsync(organizationId, messageId, credits, ct);
        }

        public Task RefundAsync(Guid organizationId, Guid messageId, string reason, CancellationToken ct)
        {
            return inner.RefundAsync(organizationId, messageId, reason, ct);
        }

        public Task<int?> BalanceAsync(Guid organizationId, CancellationToken ct)
        {
            return inner.BalanceAsync(organizationId, ct);
        }

        public Task<IReadOnlyList<(Guid OrganizationId, Guid MessageId)>> ListPendingRefundsAsync(
            DbContext db,
            int batchSize,
            CancellationToken ct
        )
        {
            return inner.ListPendingRefundsAsync(db, batchSize, ct);
        }

        public Task<IReadOnlyList<(Guid OrganizationId, Guid MessageId, int? CreditsSpent)>>
            ListPendingSettlementsAsync(DbContext db, int batchSize, CancellationToken ct)
        {
            return inner.ListPendingSettlementsAsync(db, batchSize, ct);
        }

        public Task SettleAsync(
            Guid organizationId,
            Guid messageId,
            int? creditsSpent,
            CancellationToken ct
        )
        {
            if (remaining-- > 0)
            {
                throw new InvalidOperationException("Acerto simulado em falha (teste).");
            }

            return inner.SettleAsync(organizationId, messageId, creditsSpent, ct);
        }
    }
}
