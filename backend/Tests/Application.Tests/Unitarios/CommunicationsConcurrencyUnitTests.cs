using System.Net;
using GabineteFlow.Communications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class CommunicationsConcurrencyUnitTests
{
    private static readonly DateTimeOffset Now = new(2031, 3, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AddCommunications_api_configures_shutdown_timeout_above_provider_http_timeout()
    {
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder().Build();
        services.AddCommunications(
            config,
            CommunicationsHost.Api,
            "Host=unused;Database=unused;Username=unused"
        );
        using var provider = services.BuildServiceProvider();

        var shutdownTimeout = provider.GetRequiredService<IOptions<HostOptions>>().Value.ShutdownTimeout;
        Assert.True(shutdownTimeout >= TimeSpan.FromSeconds(35));
        var namedClients = provider.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>();
        foreach (
            var name in new[] { UsenditSmsGateway.HttpClientName, ResendEmailGateway.HttpClientName }
        )
        {
            var client = new HttpClient();
            foreach (var action in namedClients.Get(name).HttpClientActions)
                action(client);
            Assert.Equal(TimeSpan.FromSeconds(30), client.Timeout);
            Assert.True(client.Timeout < shutdownTimeout);
        }
    }

    [Fact]
    public async Task Gateways_map_http_timeout_with_unlinked_token_to_unknown()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["USendit:Username"] = "subuser",
                    ["USendit:Password"] = "secret",
                    ["Resend:ApiKey"] = "key-test",
                    ["Resend:FromEmail"] = "no-reply@example.invalid",
                }
            )
            .Build();
        var factory = new StubFactory(new ThrowingHandler(() => new TaskCanceledException("http timeout")));
        var sms = new UsenditSmsGateway(factory, config, NullLogger<UsenditSmsGateway>.Instance);
        var email = new ResendEmailGateway(factory, config, logger: NullLogger<ResendEmailGateway>.Instance);

        var smsResult = await sms.SendAsync(
            new SmsSubmission(Guid.NewGuid(), "+351912345678", "Lembrete", "Gabinete"),
            CancellationToken.None
        );
        var emailResult = await email.SendAsync(
            new EmailSubmission(
                Guid.NewGuid(),
                "utente@example.invalid",
                "Ana",
                "Consulta",
                "Lembrete",
                "Gabinete",
                Guid.NewGuid()
            ),
            CancellationToken.None
        );

        Assert.Equal(
            [UsenditSmsGateway.HttpClientName, ResendEmailGateway.HttpClientName],
            factory.ClientNames
        );
        Assert.Equal(DeliveryOutcome.Unknown, smsResult.Outcome);
        Assert.Equal("usendit_timeout", smsResult.ErrorCode);
        Assert.Equal(DeliveryOutcome.Unknown, emailResult.Outcome);
        Assert.Equal("resend_timeout", emailResult.ErrorCode);
    }

    [Fact]
    public void Reminder_event_keys_stay_distinct_when_appointment_moves_back_to_original_time()
    {
        var appointmentId = Guid.NewGuid();
        var clinicId = Guid.NewGuid();
        var templateId = Guid.NewGuid();
        var settings = new CommunicationSettings(clinicId, Now);
        settings.Change(true, false, "Gabinete", null, templateId, 24, null, null, null, null, Now);
        var templates = new Dictionary<Guid, TemplateFacts>
        {
            [templateId] = new(templateId, "sms", null, "Consulta {{data_consulta}}", true),
        };
        var slot1 = Now.AddDays(3);
        var slot2 = Now.AddDays(4);

        NotificationPlan Plan(AppointmentEvent @event, DateTimeOffset startsAt, int version)
        {
            return AppointmentNotificationPlanner.Plan(
                new AppointmentNotificationContext(
                    @event,
                    new AppointmentFacts(
                        appointmentId,
                        clinicId,
                        Guid.NewGuid(),
                        Guid.NewGuid(),
                        startsAt,
                        version,
                        "Consulta"
                    ),
                    settings,
                    templates,
                    new NotificationRecipient("Ana", "+351912345678", null, true, true, false),
                    "Gabinete",
                    "Dra. Marta",
                    TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon"),
                    Now,
                    true,
                    true,
                    true,
                    false
                )
            );
        }

        var booked = Assert.Single(Plan(AppointmentEvent.Booked, slot1, 1).Messages);
        var moved = Assert.Single(Plan(AppointmentEvent.Rescheduled, slot2, 2).Messages);
        var movedBack = Assert.Single(Plan(AppointmentEvent.Rescheduled, slot1, 3).Messages);

        Assert.Equal(3, new[] { booked.EventKey, moved.EventKey, movedBack.EventKey }.Distinct().Count());
    }

    [Fact]
    public void Stored_account_failure_disables_sms_without_disabling_email_channel()
    {
        var baseline = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Communications:Delivery:Mode"] = "Sandbox",
                    ["Communications:RecipientHashKey"] = "test-only-stable-hmac-key-at-least-32-characters",
                    ["Communications:AllowedRecipients:0"] = "+351912345678",
                    ["Communications:AllowedRecipients:1"] = "utente@example.invalid",
                    ["USendit:Username"] = "global-must-not-be-used",
                    ["USendit:Password"] = "global-secret",
                    ["USendit:CreditsPerSegmentPortugal"] = "1",
                    ["USendit:CreditsPerSegmentInternational"] = "4",
                    ["Communications:Limits:SmsCreditsPerOrganizationPerDay"] = "100",
                    ["Communications:Limits:SmsCreditsPlatformPerDay"] = "100",
                    ["Resend:ApiKey"] = "resend-key",
                    ["Resend:FromEmail"] = "no-reply@example.invalid",
                    ["Resend:WebhookSigningSecret"] = "whsec_AQID",
                    ["Communications:Limits:EmailsPerOrganizationPerDay"] = "100",
                    ["Communications:Limits:EmailsPlatformPerDay"] = "100",
                }
            )
            .Build();
        var accounts = new SmsAccountConfiguration(baseline, true);
        var delivery = new DeliveryConfiguration(accounts);

        // The email overlay pins only the delivery mode: the platform Resend:* values keep applying,
        // so a missing/failed SMS account never disables the email channel.
        using var _ = accounts.Begin(EmailAccountSettings.For(null, "Sandbox"));

        Assert.False(delivery.Sms.Ready);
        Assert.True(delivery.Email.Ready);
        Assert.True(delivery.SendingEnabled);
    }

    [Fact]
    public void Planner_still_plans_email_when_sms_is_unavailable()
    {
        var clinicId = Guid.NewGuid();
        var smsTemplate = Guid.NewGuid();
        var emailTemplate = Guid.NewGuid();
        var settings = new CommunicationSettings(clinicId, Now);
        settings.Change(true, true, "Gabinete", smsTemplate, null, 24, null, emailTemplate, null, null, Now);
        var templates = new Dictionary<Guid, TemplateFacts>
        {
            [smsTemplate] = new(smsTemplate, "sms", null, "Confirmado {{data_consulta}}", true),
            [emailTemplate] = new(
                emailTemplate,
                "email",
                "Cancelamento",
                "Consulta cancelada {{data_consulta}}",
                true
            ),
        };

        var plan = AppointmentNotificationPlanner.Plan(
            new AppointmentNotificationContext(
                AppointmentEvent.Cancelled,
                new AppointmentFacts(
                    Guid.NewGuid(),
                    clinicId,
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    Now.AddDays(2),
                    2,
                    "Fisioterapia"
                ),
                settings,
                templates,
                new NotificationRecipient("Ana", "+351912345678", "ana@example.invalid", true, true, true),
                "Gabinete",
                "Dra. Marta",
                TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon"),
                Now,
                true,
                true,
                false,
                true
            )
        );

        var planned = Assert.Single(plan.Messages);
        Assert.Equal("email", planned.Channel);
        Assert.Equal(AppointmentNotificationPlanner.Cancellation, planned.MessageType);
    }

    [Fact]
    public void OutboxMessage_MarkRejected_records_injected_failed_at_timestamp()
    {
        var message = OutboxMessage.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "sms",
            "+351912345678",
            "Ana",
            null,
            "Lembrete",
            "evt-" + Guid.NewGuid(),
            AppointmentNotificationPlanner.Reminder,
            createdAt: Now
        );
        var failedAt = Now.AddMinutes(5);

        message.MarkRejected("Recusado pelo fornecedor.", failedAt);

        Assert.Equal(OutboxMessageStatus.Failed, message.Status);
        Assert.Equal(failedAt, message.FailedAt);
    }

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public List<string> ClientNames { get; } = [];

        public HttpClient CreateClient(string name)
        {
            ClientNames.Add(name);
            return new HttpClient(handler, false);
        }
    }

    private sealed class ThrowingHandler(Func<Exception> create) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            throw create();
        }
    }
}
