using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class BirthdayDispatchTests
{
    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(null)]
    public async Task Abandoned_claim_is_sent_only_when_submission_had_not_started(bool? submissionStarted)
    {
        var scenario = await SetupAsync(false, birthDate: new DateOnly(2000, 2, 29));
        await using var factory = scenario.Factory;
        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);
        await factory.Services.GetRequiredService<BirthdayDispatcher>().RunOnceAsync(default);
        var plan = Assert.Single(await MessagesAsync(scenario));
        await WriteAbandonedClaimAsync(scenario, plan.Id, submissionStarted);
        if (submissionStarted == false)
        {
            await SeedInterruptedReservationsAsync(scenario, plan);
        }

        var durableMarkerAtSubmission = false;
        scenario.Sms.ObserveSubmission = async _ =>
        {
            var stored = Assert.Single(await MessagesAsync(scenario));
            durableMarkerAtSubmission =
                stored is { SubmissionStarted: true, Status: OutboxMessageStatus.Processing };
        };

        scenario.Clock.Now = scenario.Clock.Now.AddMinutes(16);
        var worker = factory.Services.GetRequiredService<OutboxProcessor>();
        await worker.ProcessBatchAsync(default);
        await worker.ReconcileAsync(default);
        await worker.ProcessBatchAsync(default);

        Assert.Equal(
            submissionStarted == false ? OutboxMessageStatus.Accepted : OutboxMessageStatus.Unknown,
            Assert.Single(await MessagesAsync(scenario)).Status
        );
        if (submissionStarted == false)
        {
            Assert.True(durableMarkerAtSubmission);
            Assert.Single(scenario.Sms.Sent, x => x.MessageId == plan.Id);
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.False(await db.Set<SendQuotaUsage>().AnyAsync(x => x.MessageId == plan.Id));
            Assert.False(await db.Set<CommunicationReservation>().AnyAsync(x => x.Id == plan.Id));
        }
        else
        {
            Assert.Empty(scenario.Sms.Sent);
        }
    }

    private async Task SeedInterruptedReservationsAsync(Scenario scenario, OutboxMessage plan)
    {
        await using var dataSource = NpgsqlDataSource.Create(fixture.Connection);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Communications:RecipientHashKey"] = "synthetic-hash-key-for-crash-recovery-test",
                    ["Communications:Limits:SmsCreditsPerOrganizationPerDay"] = "10000",
                    ["Communications:Limits:SmsCreditsPlatformPerDay"] = "10000",
                }
            )
            .Build();
        var quota = new SendSafeguards(dataSource, configuration, scenario.Clock);
        var recipient = new RecipientGuard(dataSource, configuration);
        Assert.True(
            await quota.TryConsumeQuotaAsync(scenario.Organization, plan.Id, plan.Channel, 1, default)
        );
        Assert.True(
            (await recipient.ReserveMessageAsync(plan, scenario.Patient.ToString(), default)).Acquired
        );
    }

    [PostgresTheory]
    [InlineData(null)]
    [InlineData(nameof(DeliveryOutcome.Unknown))]
    [InlineData(nameof(DeliveryOutcome.Accepted))]
    public async Task Corrected_birthday_reuses_yearly_message_only_if_the_old_request_never_left(
        string? submittedOutcome
    )
    {
        var scenario = await SetupAsync(false, birthDate: new DateOnly(2000, 2, 29));
        await using var factory = scenario.Factory;
        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);
        var dispatcher = factory.Services.GetRequiredService<BirthdayDispatcher>();
        var worker = factory.Services.GetRequiredService<OutboxProcessor>();
        await dispatcher.RunOnceAsync(default);
        var original = Assert.Single(await MessagesAsync(scenario));
        var unsent = submittedOutcome is null;
        if (unsent)
        {
            await CorrectBirthDateAsync(scenario);
        }
        else
        {
            scenario.Sms.Result = new GatewayResult(
                Enum.Parse<DeliveryOutcome>(submittedOutcome!),
                "fixture-birthday"
            );
        }

        await worker.ProcessBatchAsync(default);
        if (!unsent)
        {
            await CorrectBirthDateAsync(scenario);
        }

        scenario.Clock.Now = scenario.Clock.Now.AddDays(1);
        await dispatcher.RunOnceAsync(default);
        var replanned = Assert.Single(await MessagesAsync(scenario));
        Assert.Equal(original.Id, replanned.Id);
        if (unsent)
        {
            Assert.Empty(scenario.Sms.Sent);
            Assert.Equal(OutboxMessageStatus.Pending, replanned.Status);
            Assert.Equal(original.ExpiresAt!.Value.AddDays(1), replanned.ExpiresAt);
            await worker.ProcessBatchAsync(default);
            Assert.Equal(OutboxMessageStatus.Accepted, Assert.Single(await MessagesAsync(scenario)).Status);
        }
        else
        {
            Assert.Equal(original.ExpiresAt, replanned.ExpiresAt);
            await worker.ProcessBatchAsync(default);
        }

        Assert.Single(scenario.Sms.Sent, x => x.MessageId == original.Id);
    }

    [PostgresTheory]
    [InlineData("pending")]
    [InlineData("processing")]
    [InlineData("failed-before-submission")]
    public async Task Restored_sms_stays_out_of_the_send_queue_and_can_reconcile(string snapshotState)
    {
        var scenario = await SetupAsync(false, birthDate: new DateOnly(2000, 2, 29));
        await using var factory = scenario.Factory;
        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);
        var dispatcher = factory.Services.GetRequiredService<BirthdayDispatcher>();
        await dispatcher.RunOnceAsync(default);
        var restored = Assert.Single(await MessagesAsync(scenario));
        var worker = factory.Services.GetRequiredService<OutboxProcessor>();
        if (snapshotState == "processing")
        {
            await WriteAbandonedClaimAsync(scenario, restored.Id, false);
        }

        if (snapshotState == "failed-before-submission")
        {
            await CorrectBirthDateAsync(scenario);
            await worker.ProcessBatchAsync(default);
            Assert.Equal(OutboxMessageStatus.Failed, Assert.Single(await MessagesAsync(scenario)).Status);
            scenario.Clock.Now = scenario.Clock.Now.AddDays(1);
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await RestoredSmsQuarantine.ApplyAsync(db, scenario.Organization, default);
        scenario.Clock.Now = scenario.Clock.Now.AddMinutes(16);
        await dispatcher.RunOnceAsync(default);
        await worker.ProcessBatchAsync(default);
        Assert.Equal(OutboxMessageStatus.Unknown, Assert.Single(await MessagesAsync(scenario)).Status);

        scenario.Sms.ReconciliationResult = new GatewayResult(
            DeliveryOutcome.Accepted,
            "fixture-after-backup"
        );
        await worker.ReconcileAsync(default);
        var reconciled = Assert.Single(await MessagesAsync(scenario));
        Assert.Equal("fixture-after-backup", reconciled.ExternalMessageId);
        Assert.Empty(scenario.Sms.Sent);
    }

    private static async Task WriteAbandonedClaimAsync(Scenario scenario, Guid id, bool? submissionStarted)
    {
        await using var scope = scenario.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Set<OutboxMessage>()
            .Where(x => x.OrganizationId == scenario.Organization && x.Id == id)
            .ExecuteUpdateAsync(set =>
                set.SetProperty(x => x.Status, OutboxMessageStatus.Processing)
                    .SetProperty(x => x.NextAttemptAt, scenario.Clock.Now)
                    .SetProperty(x => x.SubmissionStarted, submissionStarted)
            );
    }

    private static async Task CorrectBirthDateAsync(Scenario scenario)
    {
        await using var scope = scenario.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var patient = await db.Set<Patient>().SingleAsync(x => x.Id == scenario.Patient);
        patient.ChangeBirthDate(
            new DateOnly(2000, 3, 1),
            DateOnly.FromDateTime(scenario.Clock.Now.UtcDateTime)
        );
        await db.SaveChangesAsync();
    }
}
