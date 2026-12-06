using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Communications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class CommunicationsDispatchTests
{
    public sealed partial class RetryTests
    {
        [PostgresTheory]
        [InlineData("refusal", "+351912000473")]
        [InlineData("reschedule", "+351912000474")]
        [InlineData("contact", "+351912000478")]
        public async Task Reminder_respects_changes_committed_while_reserving_credits(
            string change,
            string phone
        )
        {
            var reserving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var credits = new Mock<ISmsCredits>();
            credits
                .Setup(x =>
                    x.TryReserveAsync(
                        It.IsAny<Guid>(),
                        It.IsAny<Guid>(),
                        It.IsAny<int>(),
                        It.IsAny<CancellationToken>()
                    )
                )
                .Returns(async () =>
                {
                    reserving.TrySetResult();
                    await resume.Task.WaitAsync(TimeSpan.FromSeconds(20));
                    return true;
                });
            var (factory, sms, clock, _, reminder) = await ReminderDueAsync(
                phone,
                services =>
                {
                    services.RemoveAll<ISmsCredits>();
                    services.AddSingleton(credits.Object);
                },
                new Dictionary<string, string> { ["Communications:AllowedRecipients:1"] = "+351912000477" },
                smsChoice: null
            );
            await using var ownedFactory = factory;
            using var worker = NewWorker(factory.Services, clock);
            var dispatch = worker.ProcessBatchAsync(default);
            try
            {
                await reserving.Task.WaitAsync(TimeSpan.FromSeconds(20));
                using var client = await bookings.LoginAsync(factory);
                await ChangePatientOrAppointmentAsync(client, reminder, change);
            }
            finally
            {
                resume.TrySetResult();
                await dispatch;
            }

            var stored = await ReadSmsAsync(factory.Services, reminder.Id);
            if (change == "contact")
            {
                if (stored.Status == OutboxMessageStatus.Pending)
                {
                    clock.Now = stored.NextAttemptAt;
                    await worker.ProcessBatchAsync(default);
                }
                Assert.Equal(
                    "+351912000477",
                    Assert.Single(sms.Sent, x => x.MessageId == reminder.Id).Recipient
                );
                return;
            }
            Assert.DoesNotContain(sms.Sent, x => x.MessageId == reminder.Id);
            Assert.Equal(OutboxMessageStatus.Failed, stored.Status);
        }

        private static async Task ChangePatientOrAppointmentAsync(
            HttpClient client,
            OutboxMessage reminder,
            string change
        )
        {
            var appointment = reminder.AppointmentId!.Value;
            var details = await client.GetFromJsonAsync<JsonElement>($"/api/appointments/{appointment}");
            var patient = details.GetProperty("appointment").GetProperty("patientId").GetGuid();
            if (change == "reschedule")
            {
                var startsAt = reminder.AppointmentStartsAt!.Value.AddDays(1);
                using var moved = await SendAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/appointments/{appointment}/reschedule",
                    new { startsAt = startsAt.ToString("yyyy-MM-ddTHH:mm:ssZ"), durationMinutes = 30 },
                    version: 1
                );
                Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync());
                return;
            }
            if (change == "refusal")
            {
                using var refused = await SendAsync(
                    client,
                    HttpMethod.Put,
                    $"/api/patients/{patient}/communication-preferences",
                    new
                    {
                        transactionalSmsAllowed = false,
                        transactionalEmailAllowed = true,
                        version = 1,
                    }
                );
                Assert.True(refused.IsSuccessStatusCode, await refused.Content.ReadAsStringAsync());
                return;
            }
            var current = await client.GetFromJsonAsync<JsonElement>($"/api/patients/{patient}");
            using var updated = await SendAsync(
                client,
                HttpMethod.Put,
                $"/api/patients/{patient}",
                new
                {
                    name = current.GetProperty("name").GetString(),
                    phone = "+351912000477",
                    version = current.GetProperty("version").GetInt32(),
                }
            );
            Assert.True(updated.IsSuccessStatusCode, await updated.Content.ReadAsStringAsync());
        }
    }
}
