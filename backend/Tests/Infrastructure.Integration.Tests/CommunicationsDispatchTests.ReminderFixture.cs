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
        [PostgresFact]
        public async Task Out_of_range_cost_ends_the_reminder_without_sending()
        {
            var (factory, sms, clock, _, reminder) = await ReminderDueAsync(
                "+351912000481",
                services => services.UseSingleSmsAccount(),
                new Dictionary<string, string>
                {
                    ["USendit:CreditsPerSegmentPortugal"] = "1431655766",
                    ["Communications:Limits:SmsCreditsPerOrganizationPerDay"] = "10",
                    ["Communications:Limits:SmsCreditsPlatformPerDay"] = "10",
                }
            );
            await using var ownedFactory = factory;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var content = new string('A', 310); // Three GSM-7 segments.
                await db.Set<OutboxMessage>()
                    .Where(x => x.Id == reminder.Id)
                    .ExecuteUpdateAsync(set => set.SetProperty(x => x.Content, content));
            }

            using var worker = NewWorker(factory.Services, clock);
            await worker.ProcessBatchAsync(default);
            var stored = await ReadSmsAsync(factory.Services, reminder.Id);
            Assert.Equal(OutboxMessageStatus.Failed, stored.Status);
            Assert.Contains("custo do SMS fora do intervalo", stored.LastError);
            Assert.DoesNotContain(sms.Sent, x => x.MessageId == reminder.Id);
        }

        [PostgresTheory]
        [InlineData("2", "100", "+351912000482")]
        [InlineData("100", "2", "+351912000483")]
        public async Task Single_sms_cost_above_daily_limit_is_rejected_without_postponing(
            string orgLimit,
            string platformLimit,
            string phone
        )
        {
            var (factory, sms, clock, _, reminder) = await ReminderDueAsync(
                phone,
                services => services.UseSingleSmsAccount(),
                new Dictionary<string, string>
                {
                    ["USendit:CreditsPerSegmentPortugal"] = "1",
                    ["Communications:Limits:SmsCreditsPerOrganizationPerDay"] = orgLimit,
                    ["Communications:Limits:SmsCreditsPlatformPerDay"] = platformLimit,
                }
            );
            await using var ownedFactory = factory;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var content = new string('A', 310); // Three GSM-7 segments → cost 3 > limit 2.
                await db.Set<OutboxMessage>()
                    .Where(x => x.Id == reminder.Id)
                    .ExecuteUpdateAsync(set => set.SetProperty(x => x.Content, content));
            }

            using var worker = NewWorker(factory.Services, clock);
            await worker.ProcessBatchAsync(default);
            var stored = await ReadSmsAsync(factory.Services, reminder.Id);
            Assert.Equal(OutboxMessageStatus.Failed, stored.Status);
            Assert.Contains("custo do SMS acima do limite diário", stored.LastError);
            Assert.DoesNotContain(sms.Sent, x => x.MessageId == reminder.Id);
        }

        [PostgresFact]
        public async Task Exhausted_daily_quota_still_postpones_sms_that_fits_daily_limit()
        {
            var (factory, sms, clock, organization, reminder) = await ReminderDueAsync(
                "+351912000484",
                services => services.UseSingleSmsAccount(),
                new Dictionary<string, string>
                {
                    ["USendit:CreditsPerSegmentPortugal"] = "1",
                    ["Communications:Limits:SmsCreditsPerOrganizationPerDay"] = "1",
                    ["Communications:Limits:SmsCreditsPlatformPerDay"] = "100",
                }
            );
            await using var ownedFactory = factory;
            // Exhaust today's quota with another message so this 1-credit reminder still fits tomorrow.
            var safeguards = factory.Services.GetRequiredService<ISendSafeguards>();
            Assert.True(
                await safeguards.TryConsumeQuotaAsync(organization, Guid.NewGuid(), "sms", 1, default)
            );

            using var worker = NewWorker(factory.Services, clock);
            await worker.ProcessBatchAsync(default);
            var stored = await ReadSmsAsync(factory.Services, reminder.Id);
            Assert.Equal(OutboxMessageStatus.Pending, stored.Status);
            Assert.True(stored.NextAttemptAt > clock.Now);
            Assert.Contains("Limite diário de envios atingido", stored.LastError);
            Assert.DoesNotContain(sms.Sent, x => x.MessageId == reminder.Id);
        }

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
