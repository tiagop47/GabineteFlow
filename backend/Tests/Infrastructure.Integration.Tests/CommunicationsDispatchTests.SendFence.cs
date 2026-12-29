using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Communications;
using Microsoft.EntityFrameworkCore;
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
        [InlineData("automation", "+351912000473")]
        [InlineData("template-deactivated", "+351912000476")]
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
                null
            );
            await using var ownedFactory = factory;
            var originalSettings = await ReadSettingsAsync(factory.Services, reminder.ClinicId);
            using var worker = NewWorker(factory.Services, clock);
            var dispatch = worker.ProcessBatchAsync(default);
            try
            {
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
                if (change == "automation")
                {
                    Assert.Contains("automação desligada", stored.LastError);
                }

                if (change == "template-deactivated")
                {
                    Assert.Contains("modelo removido ou desativado", stored.LastError);
                }
            }
            finally
            {
                // The clinic settings and templates are shared by the other reminder tests in this fixture.
                if (change == "automation")
                {
                    await RestoreSettingsAsync(factory.Services, originalSettings);
                }

                if (change == "template-deactivated" && reminder.TemplateId is { } templateId)
                {
                    await RestoreTemplateActiveAsync(factory.Services, reminder.ClinicId, templateId);
                }
            }
        }

        [PostgresFact]
        public async Task Switching_reminder_template_keeps_sending_already_planned_reminder()
        {
            var (factory, sms, clock, _, reminder) = await ReminderDueAsync("+351912000479", smsChoice: null);
            await using var ownedFactory = factory;
            var originalSettings = await ReadSettingsAsync(factory.Services, reminder.ClinicId);
            try
            {
                using var client = await bookings.LoginAsync(factory);
                var replacement = await CreatedAsync(
                    await SendAsync(
                        client,
                        HttpMethod.Post,
                        "/api/communications/templates",
                        new
                        {
                            name = "Lembrete substituto " + Guid.NewGuid().ToString("N")[..6],
                            channel = "sms",
                            body = "Lembrete novo {{data_consulta}} {{hora_consulta}}",
                            active = true,
                        }
                    )
                );
                var currentSettings = await client.GetFromJsonAsync<JsonElement>(
                    "/api/communications/settings"
                );
                using var switched = await SendAsync(
                    client,
                    HttpMethod.Put,
                    "/api/communications/settings",
                    new
                    {
                        smsEnabled = true,
                        birthdaySmsEnabled = true,
                        smsSender = "Gabinete",
                        reminderTemplateId = replacement,
                        reminderHoursBefore = 24,
                        version = currentSettings.GetProperty("version").GetInt32(),
                    }
                );
                Assert.True(switched.IsSuccessStatusCode, await switched.Content.ReadAsStringAsync());

                using var worker = NewWorker(factory.Services, clock);
                await worker.ProcessBatchAsync(default);
                var stored = await ReadSmsAsync(factory.Services, reminder.Id);
                Assert.Equal(OutboxMessageStatus.Accepted, stored.Status);
                Assert.Single(sms.Sent, x => x.MessageId == reminder.Id);
            }
            finally
            {
                await RestoreSettingsAsync(factory.Services, originalSettings);
            }
        }

        private static async Task<CommunicationSettings> ReadSettingsAsync(
            IServiceProvider services,
            Guid clinic
        )
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            return await db.Set<CommunicationSettings>()
                .AsNoTracking()
                .SingleAsync(x => x.ClinicId == clinic);
        }

        private static async Task RestoreSettingsAsync(
            IServiceProvider services,
            CommunicationSettings original
        )
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var current = await db.Set<CommunicationSettings>()
                .SingleAsync(x => x.ClinicId == original.ClinicId);
            db.Entry(current).CurrentValues.SetValues(original);
            await db.SaveChangesAsync();
        }

        private static async Task RestoreTemplateActiveAsync(
            IServiceProvider services,
            Guid clinicId,
            Guid templateId
        )
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var template = await db.Set<MessageTemplate>()
                .SingleAsync(x => x.ClinicId == clinicId && x.Id == templateId);
            template.SetActive(true);
            await db.SaveChangesAsync();
        }

        private static async Task ChangePatientOrAppointmentAsync(
            HttpClient client,
            OutboxMessage reminder,
            string change
        )
        {
            if (change == "template-deactivated")
            {
                var templates = await client.GetFromJsonAsync<JsonElement>("/api/communications/templates");
                var currentTemplate = templates
                    .EnumerateArray()
                    .Single(x => x.GetProperty("id").GetGuid() == reminder.TemplateId);
                using var deactivated = await SendAsync(
                    client,
                    HttpMethod.Put,
                    $"/api/communications/templates/{reminder.TemplateId}",
                    new
                    {
                        name = currentTemplate.GetProperty("name").GetString(),
                        channel = currentTemplate.GetProperty("channel").GetString(),
                        subject = currentTemplate.TryGetProperty("subject", out var subject)
                        && subject.ValueKind == JsonValueKind.String
                            ? subject.GetString()
                            : null,
                        body = currentTemplate.GetProperty("body").GetString(),
                        active = false,
                        version = currentTemplate.GetProperty("version").GetInt32(),
                    }
                );
                Assert.True(deactivated.IsSuccessStatusCode, await deactivated.Content.ReadAsStringAsync());
                return;
            }

            if (change == "automation")
            {
                var settings = await client.GetFromJsonAsync<JsonElement>("/api/communications/settings");
                using var disabled = await SendAsync(
                    client,
                    HttpMethod.Put,
                    "/api/communications/settings",
                    new
                    {
                        smsEnabled = true,
                        birthdaySmsEnabled = true,
                        smsSender = "Gabinete",
                        reminderTemplateId = (Guid?)null,
                        reminderHoursBefore = 24,
                        version = settings.GetProperty("version").GetInt32(),
                    }
                );
                Assert.True(disabled.IsSuccessStatusCode, await disabled.Content.ReadAsStringAsync());
                return;
            }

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
