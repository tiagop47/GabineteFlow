using GabineteFlow.Communications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class CommunicationsDispatchTests
{
    [PostgresFact]
    public async Task Restored_appointment_without_outbox_cannot_recreate_reminder_after_reopening()
    {
        var gate = new SwitchGate();
        var sms = new FakeSms();
        var (factory, _, appointment) = await BookedAsync(
            sms,
            "+351912000458",
            services =>
            {
                services.RemoveAll<IDeliveryGate>();
                services.AddSingleton<IDeliveryGate>(gate);
            }
        );
        await using var disposable = factory;
        Assert.Empty(await MessagesAsync(appointment));
        var configuration = factory.Services.GetRequiredService<IConfiguration>();
        configuration["GF_SMS_RESTORE_BLOCK_THROUGH"] = "2100-01-01T00:00:00Z";
        gate.Open = true;
        var recovery = factory.Services.GetRequiredService<ReminderRecovery>();
        await recovery.RunOnceAsync(default);
        await recovery.RunOnceAsync(default);
        Assert.Empty(await MessagesAsync(appointment));
        Assert.Empty(sms.Sent);
    }
}
