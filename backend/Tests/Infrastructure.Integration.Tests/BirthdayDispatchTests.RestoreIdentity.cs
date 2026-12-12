using GabineteFlow.Communications;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class BirthdayDispatchTests
{
    [PostgresTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task Xd_identity_collision_or_replaced_id_prevents_planning_and_dispatch(
        bool ambiguous,
        bool alreadyPlanned
    )
    {
        var scenario = await SetupAsync(linked: true);
        await using var factory = scenario.Factory;
        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);
        var dispatcher = factory.Services.GetRequiredService<BirthdayDispatcher>();
        if (alreadyPlanned)
            await dispatcher.RunOnceAsync(default);
        scenario.Source.Ambiguous = ambiguous;
        scenario.Source.CustomerIdOffset = ambiguous ? 0 : 1;
        await dispatcher.RunOnceAsync(default);
        await factory.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default);
        Assert.Empty(scenario.Sms.Sent);
        if (alreadyPlanned)
            Assert.Contains("identidade XD", Assert.Single(await MessagesAsync(scenario)).LastError);
        else
        {
            Assert.Empty(await MessagesAsync(scenario));
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var settings = await db.Set<CommunicationSettings>()
                .SingleAsync(x => x.ClinicId == fixture.ClinicId);
            Assert.Contains("Identidade XD", settings.BirthdayLastResult);
        }
    }

    [PostgresFact]
    public async Task Restore_before_outbox_insert_keeps_new_annual_event_paused()
    {
        var scenario = await SetupAsync(linked: false, birthDate: new(2000, 2, 29));
        await using var factory = scenario.Factory;
        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);
        var dispatcher = factory.Services.GetRequiredService<BirthdayDispatcher>();
        var worker = factory.Services.GetRequiredService<OutboxProcessor>();
        await dispatcher.RunOnceAsync(default);
        scenario.Sms.Result = new(DeliveryOutcome.Unknown);
        await worker.ProcessBatchAsync(default);
        var submitted = Assert.Single(await MessagesAsync(scenario));
        Assert.Single(scenario.Sms.Sent, x => x.MessageId == submitted.Id);
        var configuration = factory.Services.GetRequiredService<IConfiguration>();
        configuration["GF_DELIVERY_OVERRIDE"] = "Off";
        try
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            // Simulate the restored snapshot taken before this event was inserted.
            await db.Set<OutboxMessage>().Where(x => x.Id == submitted.Id).ExecuteDeleteAsync();
            Assert.Empty(await MessagesAsync(scenario));
            await RestoredSmsQuarantine.ApplyAsync(db, scenario.Organization, default);
            scenario.Clock.Now = scenario.Clock.Now.AddMinutes(15);
            await dispatcher.RunOnceAsync(default);
            await worker.ProcessBatchAsync(default);
            Assert.Single(scenario.Sms.Sent, x => x.MessageId == submitted.Id);
        }
        finally
        {
            configuration["GF_DELIVERY_OVERRIDE"] = null;
        }
    }

    [PostgresFact]
    public async Task Rate_limit_then_abandoned_retry_does_not_allow_date_correction_replanning()
    {
        var scenario = await SetupAsync(linked: false, birthDate: new(2000, 2, 29));
        await using var factory = scenario.Factory;
        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);
        var dispatcher = factory.Services.GetRequiredService<BirthdayDispatcher>();
        var worker = factory.Services.GetRequiredService<OutboxProcessor>();
        await dispatcher.RunOnceAsync(default);
        scenario.Sms.Result = new(DeliveryOutcome.NotAttempted, ErrorCode: "usendit_http_429");
        await worker.ProcessBatchAsync(default);
        var original = Assert.Single(await MessagesAsync(scenario));
        Assert.True(original.AnySubmissionStarted);
        await WriteAbandonedClaimAsync(scenario, original.Id, false);
        await CorrectBirthDateAsync(scenario);
        scenario.Clock.Now = scenario.Clock.Now.AddMinutes(16);
        await worker.ProcessBatchAsync(default);
        Assert.Equal(OutboxMessageStatus.Failed, Assert.Single(await MessagesAsync(scenario)).Status);
        scenario.Clock.Now = scenario.Clock.Now.AddDays(1);
        await dispatcher.RunOnceAsync(default);
        var final = Assert.Single(await MessagesAsync(scenario));
        Assert.Equal(OutboxMessageStatus.Failed, final.Status);
        Assert.Equal(original.ExpiresAt, final.ExpiresAt);
        Assert.Single(scenario.Sms.Sent, x => x.MessageId == original.Id);
    }
}
