using GabineteFlow.Communications;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class CommunicationsDispatchTests
{
    public sealed partial class RetryTests
    {
        private async Task<(
            WebApplicationFactory<Program> Factory,
            FakeSms Sms,
            RetryClock Clock,
            Guid Organization,
            OutboxMessage Reminder
        )> ReminderDueAsync(
            string phone,
            Action<IServiceCollection>? configure = null,
            IReadOnlyDictionary<string, string>? settings = null,
            bool? smsChoice = true
        )
        {
            var clock = new RetryClock();
            var sms = new FakeSms();
            var (factory, organization, appointment) = await bookings.BookedAsync(
                sms,
                phone,
                services =>
                {
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(clock);
                    configure?.Invoke(services);
                },
                settings: settings,
                smsChoice: smsChoice,
                startsAt: clock.Now.AddDays(2),
                onlyReminders: true
            );
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var reminder = await db.Set<OutboxMessage>()
                .AsNoTracking()
                .SingleAsync(x =>
                    x.AppointmentId == appointment && x.MessageType == AppointmentNotificationPlanner.Reminder
                );
            clock.Now = reminder.NextAttemptAt;
            return (factory, sms, clock, organization, reminder);
        }
    }
}
