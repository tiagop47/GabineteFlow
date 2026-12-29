using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class BirthdayDispatchTests
{
    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_unready_sms_channel_still_rejects_an_invalid_birthday(bool linked)
    {
        var scenario = await SetupAsync(linked, birthDate: new DateOnly(2000, 2, 29));
        await using var factory = scenario.Factory;
        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);
        await factory.Services.GetRequiredService<BirthdayDispatcher>().RunOnceAsync(default);
        var planned = Assert.Single(await MessagesAsync(scenario));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        if (linked)
        {
            await db.Set<ExternalCustomerReference>()
                .Where(x => x.PatientId == scenario.Patient)
                .ExecuteDeleteAsync();
        }
        else
        {
            var patient = await db.Set<Patient>().SingleAsync(x => x.Id == scenario.Patient);
            patient.ChangeBirthDate(
                new DateOnly(2000, 3, 1),
                DateOnly.FromDateTime(scenario.Clock.Now.UtcDateTime)
            );
            await db.SaveChangesAsync();
        }

        scenario.Source.Unavailable = true;
        scenario.Gate.Ready = false;
        await factory.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default);

        var failed = Assert.Single(await MessagesAsync(scenario));
        Assert.Equal(planned.Id, failed.Id);
        Assert.Equal(OutboxMessageStatus.Failed, failed.Status);
        Assert.Contains(linked ? "ligação XD alterada" : "sem aniversário válido", failed.LastError);
        Assert.Empty(scenario.Sms.Sent);
    }

    [PostgresFact]
    public async Task Transient_xd_failure_preserves_the_retry_budget_until_the_birthday_can_be_verified()
    {
        var scenario = await SetupAsync();
        await using var factory = scenario.Factory;
        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);
        await factory.Services.GetRequiredService<BirthdayDispatcher>().RunOnceAsync(default);
        var planned = Assert.Single(await MessagesAsync(scenario));
        var worker = factory.Services.GetRequiredService<OutboxProcessor>();
        scenario.Source.Unavailable = true;

        for (var attempt = 1; attempt <= planned.MaxAttempts + 1; attempt++)
        {
            await worker.ProcessBatchAsync(default);
            var pending = Assert.Single(await MessagesAsync(scenario));
            Assert.Equal(OutboxMessageStatus.Pending, pending.Status);
            Assert.Equal(attempt, pending.AttemptCount);
            Assert.Equal(planned.MaxAttempts + attempt, pending.MaxAttempts);
            Assert.True(pending.NextAttemptAt < planned.ExpiresAt);
            scenario.Clock.Now = pending.NextAttemptAt;
        }

        Assert.Empty(scenario.Sms.Sent);

        scenario.Source.Unavailable = false;
        await worker.ProcessBatchAsync(default);
        Assert.Equal(OutboxMessageStatus.Accepted, Assert.Single(await MessagesAsync(scenario)).Status);
        Assert.Single(scenario.Sms.Sent, x => x.MessageId == planned.Id);
    }

    [PostgresTheory]
    [InlineData(true, null)]
    [InlineData(false, null)]
    [InlineData(false, 1996)]
    public async Task A_birthday_source_changed_while_credits_are_reserved_is_never_sent(
        bool linked,
        int? replacementYear
    )
    {
        var scenario = await SetupAsync(linked, birthDate: new DateOnly(2000, 2, 29));
        await using var factory = scenario.Factory;
        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);
        await factory.Services.GetRequiredService<BirthdayDispatcher>().RunOnceAsync(default);
        var planned = Assert.Single(await MessagesAsync(scenario));
        // Credits are reserved after the date was confirmed and before the worker takes the patient lock.
        scenario
            .Credits.Setup(x =>
                x.TryReserveAsync(
                    scenario.Organization,
                    planned.Id,
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(async () =>
            {
                await ChangeBirthdaySourceAsync(scenario, linked, replacementYear);
                return true;
            });

        await factory.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default);

        var failed = Assert.Single(await MessagesAsync(scenario));
        Assert.Equal(planned.Id, failed.Id);
        Assert.Equal(OutboxMessageStatus.Failed, failed.Status);
        Assert.Contains(linked ? "ligação XD alterada" : "sem aniversário válido", failed.LastError);
        Assert.DoesNotContain(scenario.Sms.Sent, x => x.MessageId == planned.Id);
    }

    [PostgresTheory]
    [InlineData(false, true, "canal desativado")]
    [InlineData(true, false, "aniversário desligado")]
    public async Task Disabling_sms_or_birthday_while_credits_are_reserved_stops_the_birthday_send(
        bool smsEnabled,
        bool birthdaySmsEnabled,
        string expectedError
    )
    {
        var scenario = await SetupAsync(false, birthDate: new DateOnly(2000, 2, 29));
        await using var factory = scenario.Factory;
        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);
        await factory.Services.GetRequiredService<BirthdayDispatcher>().RunOnceAsync(default);
        var planned = Assert.Single(await MessagesAsync(scenario));

        CommunicationSettings originalSettings;
        await using (var readScope = factory.Services.CreateAsyncScope())
        {
            var db = readScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            originalSettings = await db.Set<CommunicationSettings>()
                .AsNoTracking()
                .SingleAsync(x => x.ClinicId == fixture.ClinicId);
        }

        scenario
            .Credits.Setup(x =>
                x.TryReserveAsync(
                    scenario.Organization,
                    planned.Id,
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(async () =>
            {
                await using var scope = factory.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var current = await db.Set<CommunicationSettings>()
                    .SingleAsync(x => x.ClinicId == fixture.ClinicId);
                current.Change(
                    smsEnabled,
                    current.EmailEnabled,
                    current.SmsSender,
                    current.ConfirmationTemplateId,
                    current.ReminderTemplateId,
                    current.ReminderHoursBefore,
                    current.RescheduleTemplateId,
                    current.CancellationTemplateId,
                    current.QuietHoursStart,
                    current.QuietHoursEnd,
                    scenario.Clock.Now,
                    birthdaySmsEnabled
                );
                await db.SaveChangesAsync();
                return true;
            });

        try
        {
            await factory.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default);
            var failed = Assert.Single(await MessagesAsync(scenario));
            Assert.Equal(planned.Id, failed.Id);
            Assert.Equal(OutboxMessageStatus.Failed, failed.Status);
            Assert.Contains(expectedError, failed.LastError);
            Assert.DoesNotContain(scenario.Sms.Sent, x => x.MessageId == planned.Id);
        }
        finally
        {
            // The clinic settings are shared by the other birthday tests in this fixture.
            await using var restoreScope = factory.Services.CreateAsyncScope();
            var db = restoreScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var current = await db.Set<CommunicationSettings>()
                .SingleAsync(x => x.ClinicId == fixture.ClinicId);
            db.Entry(current).CurrentValues.SetValues(originalSettings);
            await db.SaveChangesAsync();
        }
    }

    private static async Task ChangeBirthdaySourceAsync(Scenario scenario, bool linked, int? replacementYear)
    {
        await using var scope = scenario.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        if (linked)
        {
            await db.Set<ExternalCustomerReference>()
                .Where(x => x.PatientId == scenario.Patient)
                .ExecuteDeleteAsync();
            return;
        }

        var patient = await db.Set<Patient>().SingleAsync(x => x.Id == scenario.Patient);
        var newDate = replacementYear is { } year ? new DateOnly(year, 2, 29) : (DateOnly?)null;
        patient.ChangeBirthDate(newDate, DateOnly.FromDateTime(scenario.Clock.Now.UtcDateTime));
        await db.SaveChangesAsync();
    }
}
