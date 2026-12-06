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
}
