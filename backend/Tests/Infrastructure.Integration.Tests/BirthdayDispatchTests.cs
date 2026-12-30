using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class BirthdayDispatchTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static int customerId = 10000;

    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Mandatory_birthday_retry_never_sends_after_the_window_or_the_expiry(bool canRetry)
    {
        var scenario = await SetupAsync(false, birthDate: new DateOnly(2000, 2, 29));
        await using var factory = scenario.Factory;
        var services = factory.Services;
        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);
        await services.GetRequiredService<BirthdayDispatcher>().RunOnceAsync(default);
        var message = Assert.Single(await MessagesAsync(scenario));
        var expiry = message.ExpiresAt!.Value;
        scenario.Clock.Now = canRetry ? expiry.AddHours(-4) : expiry.AddHours(-3).AddMinutes(-1);
        scenario.Sms.Result = new GatewayResult(DeliveryOutcome.NotAttempted, ErrorCode: "usendit_http_401");
        var worker = services.GetRequiredService<OutboxProcessor>();
        await worker.ProcessBatchAsync(default);
        var after = Assert.Single(await MessagesAsync(scenario));
        Assert.Equal(canRetry ? OutboxMessageStatus.Pending : OutboxMessageStatus.Failed, after.Status);
        if (!canRetry)
        {
            Assert.Contains("contacte o paciente", after.LastError);
        }

        scenario.Clock.Now = expiry;
        await worker.ProcessBatchAsync(default);
        Assert.Equal(OutboxMessageStatus.Failed, Assert.Single(await MessagesAsync(scenario)).Status);
        Assert.Single(scenario.Sms.Sent, x => x.MessageId == message.Id);
    }

    [PostgresFact]
    public async Task Birthday_opt_out_during_extended_retries_stops_the_sms_and_refunds_the_reservation()
    {
        var scenario = await SetupAsync(false, true, new DateOnly(2000, 2, 29));
        await using var factory = scenario.Factory;
        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);
        await factory.Services.GetRequiredService<BirthdayDispatcher>().RunOnceAsync(default);
        var message = Assert.Single(await MessagesAsync(scenario));
        var worker = factory.Services.GetRequiredService<OutboxProcessor>();
        scenario.Sms.Result = new GatewayResult(DeliveryOutcome.NotAttempted, ErrorCode: "usendit_http_401");
        for (var i = 0; i < 6; i++)
        {
            await worker.ProcessBatchAsync(default);
            var pending = Assert.Single(await MessagesAsync(scenario));
            Assert.Equal(OutboxMessageStatus.Pending, pending.Status);
            Assert.Equal(i + 1, pending.AttemptCount);
            scenario.Clock.Now = pending.NextAttemptAt;
        }

        Assert.Equal(6, scenario.Sms.Sent.Count(x => x.MessageId == message.Id));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var preferences = scope.ServiceProvider.GetRequiredService<IRecipientPreferencesService>();
            var current = await preferences.GetAsync(scenario.Organization, scenario.Patient, default);
            await preferences.UpdateAsync(
                fixture.ClinicId,
                "birthday-test",
                scenario.Organization,
                scenario.Patient,
                new UpdatePatientCommunicationPreferences(true, true, false, false, current.Version, false),
                default
            );
        }

        scenario.Sms.Result = new GatewayResult(DeliveryOutcome.Accepted, "fixture-birthday");
        await worker.ProcessBatchAsync(default);
        var refused = Assert.Single(await MessagesAsync(scenario));
        Assert.Equal(OutboxMessageStatus.Failed, refused.Status);
        Assert.Equal("Não enviado: promotional_consent_required", refused.LastError);
        Assert.Equal(6, scenario.Sms.Sent.Count(x => x.MessageId == message.Id));
        scenario.Credits.Verify(
            x =>
                x.RefundAsync(
                    scenario.Organization,
                    message.Id,
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2031, 2, 28, 11, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow()
        {
            return Now;
        }
    }

    private sealed class Gate : IDeliveryGate
    {
        public bool SendingEnabled { get; set; } = true;
        public bool Ready { get; set; } = true;

        public bool ChannelReady(string channel)
        {
            return SendingEnabled && Ready;
        }
    }

    private sealed class Sms : ISmsGateway
    {
        public List<SmsSubmission> Sent { get; } = [];
        public GatewayResult Result { get; set; } = new(DeliveryOutcome.Accepted, "fake-birthday");
        public GatewayResult ReconciliationResult { get; set; } = new(DeliveryOutcome.Unknown);
        public Func<SmsSubmission, Task>? ObserveSubmission { get; set; }

        public async Task<GatewayResult> SendAsync(SmsSubmission message, CancellationToken ct)
        {
            Sent.Add(message);
            if (ObserveSubmission is { } observe)
            {
                await observe(message);
            }

            return Result;
        }

        public Task<GatewayResult> ReconcileAsync(Guid messageId, CancellationToken ct)
        {
            return Task.FromResult(ReconciliationResult);
        }
    }

    private sealed record Scenario(
        WebApplicationFactory<Program> Factory,
        Guid Patient,
        Guid Organization,
        Source Source,
        Clock Clock,
        Sms Sms,
        Gate Gate,
        Mock<ISmsCredits> Credits
    );

    private async Task<Scenario> SetupAsync(
        bool linked = true,
        bool? consent = null,
        DateOnly? birthDate = null
    )
    {
        var clock = new Clock();
        var source = new Source(fixture.Xd.ConnectionId);
        var sms = new Sms();
        var gate = new Gate();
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
            .ReturnsAsync(true);
        credits
            .Setup(x =>
                x.ListPendingRefundsAsync(
                    It.IsAny<DbContext>(),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(Array.Empty<(Guid OrganizationId, Guid MessageId)>());
        credits
            .Setup(x =>
                x.ListPendingSettlementsAsync(
                    It.IsAny<DbContext>(),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                Array.Empty<(Guid OrganizationId, Guid MessageId, int? CreditsSpent)>()
            );
        var cooldown = new Mock<IRecipientCooldown>();
        cooldown
            .Setup(x =>
                x.ReserveAsync(
                    It.IsAny<Guid>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new RecipientReservation(true));
        var safeguards = new Mock<ISendSafeguards>();
        safeguards.Setup(x => x.RecipientAllowed(It.IsAny<string>(), It.IsAny<string>())).Returns(true);
        safeguards
            .Setup(x =>
                x.TryConsumeQuotaAsync(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<string>(),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(true);
        var licensing = new Mock<ICommunicationsLicensing>();
        licensing
            .Setup(x => x.IsLicensedAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        licensing
            .Setup(x =>
                x.IsChannelLicensedAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);
        var factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("USendit:CreditsPerSegmentPortugal", "1");
            builder.UseSetting("USendit:CreditsPerSegmentInternational", "4");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISmsAccountSource>();
                services.RemoveAll<StoredSmsAccounts>();
                services.RemoveAll<SingleSmsAccount>();
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
                services.RemoveAll<IBirthdaySource>();
                services.AddSingleton<IBirthdaySource>(source);
                services.RemoveAll<ISmsGateway>();
                services.AddSingleton<ISmsGateway>(sms);
                services.RemoveAll<IDeliveryGate>();
                services.AddSingleton<IDeliveryGate>(gate);
                services.RemoveAll<ISmsCredits>();
                services.AddSingleton(credits.Object);
                services.RemoveAll<IRecipientCooldown>();
                services.AddSingleton(cooldown.Object);
                services.RemoveAll<ISendSafeguards>();
                services.AddSingleton(safeguards.Object);
                services.RemoveAll<ICommunicationsLicensing>();
                services.AddSingleton(licensing.Object);
            });
        });
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<ApplicationDbContext>();
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var app = services.GetRequiredService<IClinicApplicationService>();
        var context = new ClinicContext(fixture.ClinicId, "birthday-test");
        var patient = await app.CreatePatientAsync(
            context,
            new CreatePatient("Aniversário teste", Phone: "912000701", BirthDate: birthDate),
            default
        );
        if (linked)
        {
            var id = Interlocked.Increment(ref customerId);
            await app.LinkPatientAsync(context, patient.Id, id, default);
            source.Dates[$"key-{id}"] = new DateOnly(2000, 2, 29);
        }

        if (consent is { } choice)
        {
            var preferences = services.GetRequiredService<IRecipientPreferencesService>();
            await preferences.UpdateAsync(
                fixture.ClinicId,
                "birthday-test",
                organization,
                patient.Id,
                new UpdatePatientCommunicationPreferences(true, true, false, false, 1, choice),
                default
            );
        }

        var settings = services.GetRequiredService<ICommunicationSettingsService>();
        var current = await settings.GetAsync(fixture.ClinicId, default);
        await settings.SaveAsync(
            fixture.ClinicId,
            "birthday-test",
            new SaveCommunicationSettings(
                true,
                false,
                "Gabinete",
                null,
                null,
                24,
                null,
                null,
                null,
                null,
                current.Version,
                true
            ),
            default
        );
        return new Scenario(factory, patient.Id, organization, source, clock, sms, gate, credits);
    }

    private async Task<List<OutboxMessage>> MessagesAsync(Scenario scenario)
    {
        await using var scope = scenario.Factory.Services.CreateAsyncScope();
        return await scope
            .ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Set<OutboxMessage>()
            .AsNoTracking()
            .Where(x => x.BirthdayPatientId == scenario.Patient)
            .ToListAsync();
    }

    [PostgresFact]
    public async Task Birthday_is_persisted_for_noon_once_across_concurrent_runs_and_worker_restart()
    {
        var scenario = await SetupAsync();
        await using var factory = scenario.Factory;
        var dispatcher = factory.Services.GetRequiredService<BirthdayDispatcher>();
        await Task.WhenAll(dispatcher.RunOnceAsync(default), dispatcher.RunOnceAsync(default));
        var message = Assert.Single(await MessagesAsync(scenario));
        Assert.Equal(new DateTimeOffset(2031, 2, 28, 12, 0, 0, TimeSpan.Zero), message.NextAttemptAt);
        Assert.Equal(BirthdaySchedule.Key(scenario.Organization, scenario.Patient, 2031), message.EventKey);
        Assert.Equal(OutboxMessageStatus.Pending, message.Status);
        await factory.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default);
        Assert.Empty(scenario.Sms.Sent);
        // New worker instance, same persistent queue; recovery after noon stays in the birthday's own day.
        var restarted = ActivatorUtilities.CreateInstance<BirthdayDispatcher>(factory.Services);
        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);
        await restarted.RunOnceAsync(default);
        await factory.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default);
        Assert.Single(scenario.Sms.Sent);
        Assert.Equal(OutboxMessageStatus.Accepted, Assert.Single(await MessagesAsync(scenario)).Status);
        factory.Services.GetRequiredService<IConfiguration>()["Retention:OutboxDays"] = "0";
        await factory.Services.GetRequiredService<OutboxRetention>().RunOnceAsync(default);
        await dispatcher.RunOnceAsync(default);
        await factory.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default);
        Assert.Single(scenario.Sms.Sent);
    }

    [PostgresTheory]
    [InlineData(false, null, false)]
    [InlineData(true, false, false)]
    [InlineData(true, null, true)]
    public async Task Eligibility_requires_an_xd_link_and_respects_recorded_refusal(
        bool linked,
        bool? choice,
        bool expected
    )
    {
        var scenario = await SetupAsync(linked, choice);
        await using var factory = scenario.Factory;
        await factory.Services.GetRequiredService<BirthdayDispatcher>().RunOnceAsync(default);
        Assert.Equal(expected ? 1 : 0, (await MessagesAsync(scenario)).Count);
    }

    [PostgresFact]
    public async Task Saving_preferences_without_campaign_consent_keeps_the_birthday()
    {
        // Regression: the birthday followed the campaign box, saved unticked, so refusing only emails or saving the
        // form as shown silently stopped it. An older client that omits the field keeps it as well.
        var scenario = await SetupAsync();
        await using var factory = scenario.Factory;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var preferences = scope.ServiceProvider.GetRequiredService<IRecipientPreferencesService>();
            var saved = await preferences.UpdateAsync(
                fixture.ClinicId,
                "birthday-test",
                scenario.Organization,
                scenario.Patient,
                new UpdatePatientCommunicationPreferences(true, false, false, false, 1),
                default
            );
            Assert.True(saved.BirthdaySmsAllowed);
            Assert.False(saved.PromotionalSmsConsent);
        }

        await factory.Services.GetRequiredService<BirthdayDispatcher>().RunOnceAsync(default);
        var message = Assert.Single(await MessagesAsync(scenario));
        Assert.StartsWith("Parabens, Aniversario!", message.Content);

        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);
        await factory.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default);
        Assert.Single(scenario.Sms.Sent);
    }

    [PostgresFact]
    public async Task An_inactive_patient_saves_a_full_refusal_without_the_birthday_field()
    {
        var scenario = await SetupAsync();
        await using var factory = scenario.Factory;
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var patient = await db.Patients.SingleAsync(x => x.Id == scenario.Patient);
        patient.Deactivate();
        await db.SaveChangesAsync();

        var saved = await scope
            .ServiceProvider.GetRequiredService<IRecipientPreferencesService>()
            .UpdateAsync(
                fixture.ClinicId,
                "birthday-test",
                scenario.Organization,
                scenario.Patient,
                new UpdatePatientCommunicationPreferences(false, false, false, false, 1),
                default
            );

        Assert.False(saved.BirthdaySmsAllowed);
        await factory.Services.GetRequiredService<BirthdayDispatcher>().RunOnceAsync(default);
        Assert.Empty(await MessagesAsync(scenario));
    }

    [PostgresFact]
    public async Task Missing_dates_a_changed_connection_or_unavailable_xd_never_queue_a_birthday()
    {
        var scenario = await SetupAsync();
        await using var factory = scenario.Factory;
        var dispatcher = factory.Services.GetRequiredService<BirthdayDispatcher>();
        var key = Assert.Single(scenario.Source.Dates).Key;
        scenario.Source.Dates[key] = null;
        await dispatcher.RunOnceAsync(default);
        Assert.Empty(await MessagesAsync(scenario));
        scenario.Source.Dates[key] = new DateOnly(2000, 2, 29);
        scenario.Source.ConnectionId = Guid.NewGuid();
        await dispatcher.RunOnceAsync(default);
        Assert.Empty(await MessagesAsync(scenario));
        scenario.Source.Unavailable = true;
        await dispatcher.RunOnceAsync(default);
        Assert.Empty(await MessagesAsync(scenario));
    }

    [PostgresFact]
    public async Task A_queued_birthday_expires_at_midnight_and_is_never_sent_the_next_day()
    {
        var scenario = await SetupAsync();
        await using var factory = scenario.Factory;
        await factory.Services.GetRequiredService<BirthdayDispatcher>().RunOnceAsync(default);
        scenario.Clock.Now = new DateTimeOffset(2031, 3, 1, 0, 1, 0, TimeSpan.Zero);
        await factory.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default);
        Assert.Empty(scenario.Sms.Sent);
        Assert.Equal(OutboxMessageStatus.Failed, Assert.Single(await MessagesAsync(scenario)).Status);
    }

    [PostgresFact]
    public async Task A_refusal_after_planning_or_an_empty_balance_prevents_delivery()
    {
        var scenario = await SetupAsync();
        await using var factory = scenario.Factory;
        await factory.Services.GetRequiredService<BirthdayDispatcher>().RunOnceAsync(default);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope
                .ServiceProvider.GetRequiredService<IRecipientPreferencesService>()
                .UpdateAsync(
                    fixture.ClinicId,
                    "birthday-test",
                    scenario.Organization,
                    scenario.Patient,
                    new UpdatePatientCommunicationPreferences(true, true, false, false, 1, false),
                    default
                );
        }

        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);
        await factory.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default);
        Assert.Empty(scenario.Sms.Sent);
        Assert.Equal(OutboxMessageStatus.Failed, Assert.Single(await MessagesAsync(scenario)).Status);

        var empty = await SetupAsync();
        await using var second = empty.Factory;
        await second.Services.GetRequiredService<BirthdayDispatcher>().RunOnceAsync(default);
        empty
            .Credits.Setup(x =>
                x.TryReserveAsync(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(false);
        empty.Clock.Now = empty.Clock.Now.AddHours(2);
        var worker = second.Services.GetRequiredService<OutboxProcessor>();
        await worker.ProcessBatchAsync(default);
        await worker.ProcessBatchAsync(default);
        Assert.Empty(empty.Sms.Sent);
        Assert.Equal(OutboxMessageStatus.Failed, Assert.Single(await MessagesAsync(empty)).Status);
    }

    [PostgresFact]
    public async Task Two_clinics_of_one_company_plan_only_one_birthday_for_the_same_patient()
    {
        var scenario = await SetupAsync();
        await using var factory = scenario.Factory;
        await using var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        var repository = new AdminRepository(admin);
        var provisioner = new AdminApplicationService(repository, scenario.Clock);
        var company = await provisioner.CreateOrganizationAsync(
            "birthday-test",
            new CreateOrganizationRequest("Clínica teste", null, null, "Sede", "Europe/Lisbon", null),
            default
        );
        var first = Assert.Single(await repository.ListEstablishmentsAsync(company.Id, default));
        var second = await provisioner.CreateEstablishmentAsync(
            "birthday-test",
            company.Id,
            new CreateEstablishmentRequest("Filial", "Europe/Lisbon"),
            default
        );
        await using var scope = factory.Services.CreateAsyncScope();
        var app = scope.ServiceProvider.GetRequiredService<IClinicApplicationService>();
        var firstContext = new ClinicContext(first.Id, "birthday-test");
        var patient = await app.CreatePatientAsync(
            firstContext,
            new CreatePatient("Paciente partilhado", Phone: "912000702"),
            default
        );
        var id = Interlocked.Increment(ref customerId);
        scenario.Source.Dates.Clear();
        scenario.Source.Dates[$"key-{id}"] = new DateOnly(2000, 2, 29);
        foreach (var clinic in new[] { first.Id, second.Id })
        {
            await app.LinkPatientAsync(new ClinicContext(clinic, "birthday-test"), patient.Id, id, default);
            await scope
                .ServiceProvider.GetRequiredService<ICommunicationSettingsService>()
                .SaveAsync(
                    clinic,
                    "birthday-test",
                    new SaveCommunicationSettings(
                        true,
                        false,
                        "Gabinete",
                        null,
                        null,
                        24,
                        null,
                        null,
                        null,
                        null,
                        0
                    ),
                    default
                );
        }

        var dispatcher = factory.Services.GetRequiredService<BirthdayDispatcher>();
        await Task.WhenAll(dispatcher.RunOnceAsync(default), dispatcher.RunOnceAsync(default));
        var message = Assert.Single(
            await MessagesAsync(scenario with { Patient = patient.Id, Organization = company.Id })
        );
        Assert.Contains(message.ClinicId, new[] { first.Id, second.Id });
        Assert.Equal(BirthdaySchedule.Key(company.Id, patient.Id, 2031), message.EventKey);
    }

    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_unlinked_patient_is_greeted_by_the_clinic_of_their_last_visit_if_it_sends_birthdays(
        bool lastClinicSends
    )
    {
        var scenario = await SetupAsync(false);
        await using var factory = scenario.Factory;
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<ApplicationDbContext>();
        var branch = new Clinic(Guid.NewGuid(), "Filial");
        db.Clinics.Add(branch);
        db.ClinicOrganizations.Add(new ClinicOrganization(branch.Id, scenario.Organization));
        await db.SaveChangesAsync();
        var clinics = new[] { fixture.ClinicId, branch.Id };
        // Whichever clinic the dispatcher visits last is the one the patient belongs to.
        var first = clinics.Min();
        var last = clinics.Max();
        var app = services.GetRequiredService<IClinicApplicationService>();
        var patient = await app.CreatePatientAsync(
            new ClinicContext(first, "birthday-test"),
            new CreatePatient("Paciente da filial", Phone: "912000703", BirthDate: new DateOnly(2000, 2, 28)),
            default
        );
        var settings = services.GetRequiredService<ICommunicationSettingsService>();

        async Task Birthdays(Guid clinic, bool enabled)
        {
            await settings.SaveAsync(
                clinic,
                "birthday-test",
                new SaveCommunicationSettings(
                    true,
                    false,
                    "Gabinete",
                    null,
                    null,
                    24,
                    null,
                    null,
                    null,
                    null,
                    (await settings.GetAsync(clinic, default)).Version,
                    enabled
                ),
                default
            );
        }

        foreach (var clinic in clinics)
        {
            await Birthdays(clinic, clinic != last || lastClinicSends);
        }

        var domainPatient = await db.Patients.SingleAsync(x => x.Id == patient.Id);
        var service = new Service(last, "Consulta", 30, 10);
        var practitioner = new Practitioner(last, "Profissional");
        db.AddRange(service, practitioner);
        db.Add(
            Appointment.Schedule(
                last,
                domainPatient,
                service,
                practitioner,
                scenario.Clock.Now.AddDays(-30),
                null,
                null,
                null
            )
        );
        await db.SaveChangesAsync();

        await factory.Services.GetRequiredService<BirthdayDispatcher>().RunOnceAsync(default);

        var message = Assert.Single(await MessagesAsync(scenario with { Patient = patient.Id }));
        Assert.Equal(lastClinicSends ? last : first, message.ClinicId);

        // This database is shared: other scenarios run on the same day and must not see any of this.
        await Birthdays(branch.Id, false);
        await db.Set<OutboxMessage>().Where(x => x.BirthdayPatientId == patient.Id).ExecuteDeleteAsync();
        await db
            .Patients.Where(x => x.Id == patient.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Active, false));
    }

    [PostgresFact]
    public async Task Birthday_respects_readiness_and_licence_revocation()
    {
        var scenario = await SetupAsync();
        await using var factory = scenario.Factory;
        var dispatcher = factory.Services.GetRequiredService<BirthdayDispatcher>();
        scenario.Gate.SendingEnabled = false;
        await dispatcher.RunOnceAsync(default);
        Assert.Empty(await MessagesAsync(scenario));
        scenario.Gate.SendingEnabled = true;

        await dispatcher.RunOnceAsync(default);
        var worker = factory.Services.GetRequiredService<OutboxProcessor>();
        await worker.ProcessBatchAsync(default);
        Assert.Empty(scenario.Sms.Sent);
        Assert.Equal(OutboxMessageStatus.Pending, Assert.Single(await MessagesAsync(scenario)).Status);
        scenario.Clock.Now = scenario.Clock.Now.AddHours(4);
        var licensing = Mock.Get(factory.Services.GetRequiredService<ICommunicationsLicensing>());
        licensing
            .Setup(x => x.IsLicensedAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        await worker.ProcessBatchAsync(default);
        Assert.Empty(scenario.Sms.Sent);
        Assert.Equal(OutboxMessageStatus.Failed, Assert.Single(await MessagesAsync(scenario)).Status);
    }

    [PostgresFact]
    public async Task Birthday_is_sent_at_noon_even_inside_campaign_quiet_hours()
    {
        var scenario = await SetupAsync();
        await using var factory = scenario.Factory;
        var dispatcher = factory.Services.GetRequiredService<BirthdayDispatcher>();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<ICommunicationSettingsService>();
            var current = await settings.GetAsync(fixture.ClinicId, default);
            await settings.SaveAsync(
                fixture.ClinicId,
                "birthday-test",
                new SaveCommunicationSettings(
                    true,
                    false,
                    "Gabinete",
                    null,
                    null,
                    24,
                    null,
                    null,
                    new TimeOnly(11, 0),
                    new TimeOnly(14, 0),
                    current.Version
                ),
                default
            );
        }

        await dispatcher.RunOnceAsync(default);
        // 13:00 in Lisbon, inside the 11:00–14:00 campaign silence.
        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);
        await factory.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default);
        Assert.Single(scenario.Sms.Sent);
    }

    [PostgresFact]
    public async Task Turning_birthdays_off_is_persistent_and_an_older_settings_request_does_not_turn_them_back_on()
    {
        var scenario = await SetupAsync();
        await using var factory = scenario.Factory;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<ICommunicationSettingsService>();
            var current = await settings.GetAsync(fixture.ClinicId, default);
            var disabled = await settings.SaveAsync(
                fixture.ClinicId,
                "birthday-test",
                new SaveCommunicationSettings(
                    true,
                    false,
                    "Gabinete",
                    null,
                    null,
                    24,
                    null,
                    null,
                    null,
                    null,
                    current.Version,
                    false
                ),
                default
            );
            Assert.False(disabled.BirthdaySmsEnabled);
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<ICommunicationSettingsService>();
            var current = await settings.GetAsync(fixture.ClinicId, default);
            Assert.False(current.BirthdaySmsEnabled);
            var unchanged = await settings.SaveAsync(
                fixture.ClinicId,
                "birthday-test",
                new SaveCommunicationSettings(
                    true,
                    false,
                    "Gabinete",
                    null,
                    null,
                    24,
                    null,
                    null,
                    null,
                    null,
                    current.Version
                ),
                default
            );
            Assert.False(unchanged.BirthdaySmsEnabled);
        }

        await factory.Services.GetRequiredService<BirthdayDispatcher>().RunOnceAsync(default);
        Assert.Empty(await MessagesAsync(scenario));
    }

    [PostgresFact]
    public async Task A_birthday_follows_the_current_contact_and_the_old_number_is_never_sent_to()
    {
        var scenario = await SetupAsync();
        await using var factory = scenario.Factory;
        await factory.Services.GetRequiredService<BirthdayDispatcher>().RunOnceAsync(default);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var app = scope.ServiceProvider.GetRequiredService<IClinicApplicationService>();
            var patient = await app.GetPatientAsync(fixture.ClinicId, scenario.Patient, default);
            await app.UpdatePatientAsync(
                new ClinicContext(fixture.ClinicId, "birthday-test"),
                scenario.Patient,
                new UpdatePatient(
                    patient.Name,
                    patient.Email,
                    "912000799",
                    patient.TaxNumber,
                    patient.Version
                ),
                default
            );
        }

        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);
        await factory.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default);
        Assert.Equal("+351912000799", Assert.Single(scenario.Sms.Sent).Recipient);
    }

    [PostgresFact]
    public async Task Crossing_midnight_during_credit_checks_never_calls_the_provider()
    {
        var scenario = await SetupAsync();
        await using var factory = scenario.Factory;
        await factory.Services.GetRequiredService<BirthdayDispatcher>().RunOnceAsync(default);
        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);
        scenario
            .Credits.Setup(x =>
                x.TryReserveAsync(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(() =>
            {
                scenario.Clock.Now = new DateTimeOffset(2031, 3, 1, 0, 0, 0, TimeSpan.Zero);
                return true;
            });
        await factory.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default);
        Assert.Empty(scenario.Sms.Sent);
        var message = Assert.Single(await MessagesAsync(scenario));
        Assert.Equal(OutboxMessageStatus.Failed, message.Status);
        // The clock jump also makes messages left by other tests of the shared company due: only this one counts.
        scenario.Credits.Verify(
            x =>
                x.RefundAsync(
                    scenario.Organization,
                    message.Id,
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [PostgresFact]
    public async Task A_patient_without_xd_uses_the_date_on_the_record_even_while_xd_is_unavailable()
    {
        var scenario = await SetupAsync(false, birthDate: new DateOnly(2000, 2, 29));
        await using var factory = scenario.Factory;
        scenario.Source.Unavailable = true;
        await factory.Services.GetRequiredService<BirthdayDispatcher>().RunOnceAsync(default);
        var queued = Assert.Single(await MessagesAsync(scenario));
        Assert.Null(queued.BirthdayConnectionId);
        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);
        await factory.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default);
        Assert.Contains(scenario.Sms.Sent, x => x.MessageId == queued.Id);
        Assert.Equal(OutboxMessageStatus.Accepted, Assert.Single(await MessagesAsync(scenario)).Status);
    }

    [PostgresFact]
    public async Task Linking_a_record_makes_xd_authoritative_and_the_date_read_only_on_the_backend()
    {
        var scenario = await SetupAsync(false, birthDate: new DateOnly(2000, 2, 29));
        await using var factory = scenario.Factory;
        await using var scope = factory.Services.CreateAsyncScope();
        var app = scope.ServiceProvider.GetRequiredService<IClinicApplicationService>();
        var context = new ClinicContext(fixture.ClinicId, "birthday-test");
        var customer = Interlocked.Increment(ref customerId);
        fixture.Xd.Birthdays[$"key-{customer}"] = new DateOnly(1990, 8, 15);
        scenario.Source.Dates[$"key-{customer}"] = new DateOnly(1990, 8, 15);
        await app.LinkPatientAsync(context, scenario.Patient, customer, default);
        var patient = await app.GetPatientAsync(fixture.ClinicId, scenario.Patient, default);
        Assert.True(patient.BirthDateReadOnly);
        Assert.Equal(new DateOnly(1990, 8, 15), patient.BirthDate);
        Assert.Equal(new DateOnly(2000, 2, 29), patient.LocalBirthDate);
        await Assert.ThrowsAsync<DomainException>(() =>
            app.UpdatePatientAsync(
                context,
                patient.Id,
                new UpdatePatient(
                    patient.Name,
                    patient.Email,
                    patient.Phone,
                    patient.TaxNumber,
                    patient.Version
                )
                {
                    BirthDate = new DateOnly(2000, 2, 29),
                },
                default
            )
        );
        await factory.Services.GetRequiredService<BirthdayDispatcher>().RunOnceAsync(default);
        Assert.Empty(await MessagesAsync(scenario));
        var stored = await scope
            .ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Patients.AsNoTracking()
            .SingleAsync(x => x.Id == patient.Id);
        Assert.Equal(new DateOnly(2000, 2, 29), stored.BirthDate);
        var exported = await scope
            .ServiceProvider.GetRequiredService<GabineteFlow.Application.Services.PatientPrivacyService>()
            .ExportAsync(context, patient.Id, default);
        Assert.Equal(new DateOnly(2000, 2, 29), exported.Patient.LocalBirthDate);
    }

    [PostgresFact]
    public async Task Local_date_can_be_changed_cleared_and_exported_and_is_erased_by_anonymization()
    {
        var scenario = await SetupAsync(false, birthDate: new DateOnly(2000, 2, 29));
        await using var factory = scenario.Factory;
        await using var scope = factory.Services.CreateAsyncScope();
        var app = scope.ServiceProvider.GetRequiredService<IClinicApplicationService>();
        var context = new ClinicContext(fixture.ClinicId, "birthday-test");
        var patient = await app.GetPatientAsync(fixture.ClinicId, scenario.Patient, default);
        Assert.False(patient.BirthDateReadOnly);
        // An older client omits BirthDate: the stored date is preserved.
        patient = await app.UpdatePatientAsync(
            context,
            patient.Id,
            new UpdatePatient(patient.Name, patient.Email, patient.Phone, patient.TaxNumber, patient.Version),
            default
        );
        Assert.Equal(new DateOnly(2000, 2, 29), patient.BirthDate);
        patient = await app.UpdatePatientAsync(
            context,
            patient.Id,
            new UpdatePatient(patient.Name, patient.Email, patient.Phone, patient.TaxNumber, patient.Version)
            {
                BirthDate = null,
            },
            default
        );
        Assert.Null(patient.BirthDate);
        patient = await app.UpdatePatientAsync(
            context,
            patient.Id,
            new UpdatePatient(patient.Name, patient.Email, patient.Phone, patient.TaxNumber, patient.Version)
            {
                BirthDate = new DateOnly(2030, 2, 28),
            },
            default
        );
        var privacy =
            scope.ServiceProvider.GetRequiredService<GabineteFlow.Application.Services.PatientPrivacyService>();
        var exported = await privacy.ExportAsync(context, patient.Id, default);
        Assert.Equal(new DateOnly(2030, 2, 28), exported.Patient.BirthDate);
        await privacy.AnonymizeAsync(
            context,
            patient.Id,
            new AnonymizePatient(patient.Name, patient.Version),
            default
        );
        var anonymous = await app.GetPatientAsync(fixture.ClinicId, patient.Id, default);
        Assert.True(anonymous.IsAnonymized);
        Assert.Null(anonymous.BirthDate);
    }

    [PostgresFact]
    public async Task Unreadable_sms_account_records_clinic_status_and_returns_zero_without_throwing()
    {
        var scenario = await SetupAsync(false, birthDate: new DateOnly(2000, 2, 29));
        await using var baseFactory = scenario.Factory;
        await using var factory = baseFactory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISmsAccountSource>();
                services.AddSingleton<ISmsAccountSource>(new ThrowingSmsAccountSource());
            })
        );
        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);

        var queued = await factory.Services.GetRequiredService<BirthdayDispatcher>().RunOnceAsync(default);

        Assert.Equal(0, queued);
        await using var scope = factory.Services.CreateAsyncScope();
        var settings = await scope
            .ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Set<CommunicationSettings>()
            .AsNoTracking()
            .SingleAsync(x => x.ClinicId == fixture.ClinicId);
        Assert.Equal(scenario.Clock.Now, settings.BirthdayCheckedAt);
        Assert.Equal(
            "Configuração SMS indisponível; nenhum aniversário agendado.",
            settings.BirthdayLastResult
        );
    }

    private sealed class ThrowingSmsAccountSource : ISmsAccountSource
    {
        public Task<IReadOnlyDictionary<string, string?>?> LoadAsync(
            Guid organizationId,
            CancellationToken ct
        )
        {
            throw new InvalidOperationException("Falha sintética ao ler conta SMS");
        }
    }

    private sealed class CountingThrowingBirthdaySource : IBirthdaySource
    {
        public int Calls { get; private set; }

        public Task<BirthdaySourceSnapshot> ReadAsync(
            Guid clinicId,
            IReadOnlyCollection<string> customerKeys,
            CancellationToken ct
        )
        {
            Calls++;
            throw new InvalidOperationException("XD indisponível durante retry");
        }
    }

    [PostgresFact]
    public async Task Unreadable_sms_account_skips_xd_read_during_mandatory_birthday_retry()
    {
        var scenario = await SetupAsync(true, birthDate: new DateOnly(2000, 2, 29));
        await using var baseFactory = scenario.Factory;
        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);
        Assert.Equal(
            1,
            await baseFactory.Services.GetRequiredService<BirthdayDispatcher>().RunOnceAsync(default)
        );

        var xdSource = new CountingThrowingBirthdaySource();
        await using var factory = baseFactory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISmsAccountSource>();
                services.AddSingleton<ISmsAccountSource>(new ThrowingSmsAccountSource());
                services.RemoveAll<IBirthdaySource>();
                services.AddSingleton<IBirthdaySource>(xdSource);
            })
        );

        Assert.Equal(
            1,
            await factory.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default)
        );

        Assert.Equal(0, xdSource.Calls);
        await using var scope = factory.Services.CreateAsyncScope();
        var message = await scope
            .ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Set<OutboxMessage>()
            .AsNoTracking()
            .SingleAsync(x => x.BirthdayPatientId == scenario.Patient);
        Assert.Equal(OutboxMessageStatus.Pending, message.Status);
        Assert.Equal(1, message.AttemptCount);
        Assert.Equal(6, message.MaxAttempts);
        Assert.Contains("Conta SMS da organização ilegível", message.LastError);
    }

    [PostgresFact]
    public async Task Birthday_keyset_pagination_never_skips_boundary_patient_when_earlier_page_shrinks()
    {
        var scenario = await SetupAsync(true, birthDate: new DateOnly(2000, 2, 29));
        await using var baseFactory = scenario.Factory;
        Guid? deletedOnFirstPage = null;
        var expectedBirthdayPatients = new HashSet<Guid>();
        await using (var seedScope = baseFactory.Services.CreateAsyncScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            // Seed 204 extra patients so the run spans two 200-row pages; the linked patient triggers ReadAsync on page 1.
            var extras = Enumerable
                .Range(0, 204)
                .Select(i => new Patient(
                    scenario.Organization,
                    $"Paginacao {i}",
                    scenario.Clock.Now,
                    phone: "+351912000491",
                    birthDate: new DateOnly(2000, 2, 29)
                ))
                .ToList();
            db.Patients.AddRange(extras);
            await db.SaveChangesAsync();

            var extraIds = extras.Select(x => x.Id).ToHashSet();
            var ordered = await db
                .Patients.AsNoTracking()
                .Where(x => x.OrganizationId == scenario.Organization)
                .OrderBy(x => x.Id)
                .Select(x => x.Id)
                .ToListAsync();
            // Link one active patient seeded by this test on page 1 so ReadAsync is guaranteed on page 1.
            var extraOnPage1 = ordered.Take(200).Where(extraIds.Contains).ToList();
            var linkedExtra = extraOnPage1[0];
            var key = "PAGE1-" + Interlocked.Increment(ref customerId);
            db.Set<ExternalCustomerReference>()
                .Add(
                    new ExternalCustomerReference(
                        fixture.ClinicId,
                        linkedExtra,
                        fixture.Xd.ConnectionId,
                        customerId,
                        key,
                        scenario.Clock.Now
                    )
                );
            await db.SaveChangesAsync();
            // Pick a different unlinked patient seeded by this test on page 1 to delete during page 1's XD read.
            deletedOnFirstPage = extraOnPage1[1];
            foreach (var id in extraIds)
            {
                if (id != linkedExtra && id != deletedOnFirstPage.Value)
                {
                    expectedBirthdayPatients.Add(id);
                }
            }
        }

        var shrunk = false;
        await using var factory = baseFactory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IBirthdaySource>();
                services.AddSingleton<IBirthdaySource>(sp => new ShrinkingPageSource(
                    fixture.Xd.ConnectionId,
                    async ct =>
                    {
                        if (shrunk)
                        {
                            return;
                        }

                        shrunk = true;
                        await using var scope = sp.GetRequiredService<IServiceScopeFactory>()
                            .CreateAsyncScope();
                        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                        await db
                            .Patients.Where(x => x.Id == deletedOnFirstPage!.Value)
                            .ExecuteDeleteAsync(ct);
                    }
                ));
            })
        );
        scenario.Clock.Now = scenario.Clock.Now.AddHours(2);

        await factory.Services.GetRequiredService<BirthdayDispatcher>().RunOnceAsync(default);

        Assert.True(shrunk);
        await using var verifyScope = factory.Services.CreateAsyncScope();
        var queuedPatients = (
            await verifyScope
                .ServiceProvider.GetRequiredService<ApplicationDbContext>()
                .Set<OutboxMessage>()
                .AsNoTracking()
                .Where(x =>
                    x.OrganizationId == scenario.Organization
                    && x.MessageType == BirthdaySchedule.MessageType
                    && x.BirthdayPatientId != null
                )
                .Select(x => x.BirthdayPatientId!.Value)
                .ToListAsync()
        ).ToHashSet();
        Assert.All(expectedBirthdayPatients, id => Assert.Contains(id, queuedPatients));
    }

    private sealed class ShrinkingPageSource(Guid connectionId, Func<CancellationToken, Task> onFirstRead)
        : IBirthdaySource
    {
        public async Task<BirthdaySourceSnapshot> ReadAsync(
            Guid clinic,
            IReadOnlyCollection<string> keys,
            CancellationToken ct
        )
        {
            await onFirstRead(ct);
            return new BirthdaySourceSnapshot(connectionId, []);
        }
    }
}
