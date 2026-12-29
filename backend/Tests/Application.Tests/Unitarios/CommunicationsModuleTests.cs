using System.Net;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Exceptions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace GabineteFlow.Application.Tests.Unitarios;

// Pure planning rules and the uSendit protocol (API spec v2.3.2), without network or database.
public sealed class CommunicationsModuleTests
{
    [Fact]
    public void Generic_communications_license_does_not_grant_sms_channel()
    {
        var plan = AppointmentNotificationPlanner.Plan(
            Context(AppointmentEvent.Booked) with
            {
                SmsLicensed = false,
            }
        );
        Assert.Empty(plan.Messages);
        Assert.NotEmpty(plan.Skipped);
    }

    private static readonly DateTimeOffset Now = new(2031, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Confirmation = Guid.NewGuid();
    private static readonly Guid Reminder = Guid.NewGuid();
    private static readonly Guid Reschedule = Guid.NewGuid();
    private static readonly Guid Cancellation = Guid.NewGuid();

    private static AppointmentNotificationContext Context(
        AppointmentEvent @event,
        DateTimeOffset? startsAt = null,
        string? phone = "+351 912 345 678",
        bool smsAllowed = true,
        bool sending = true,
        int version = 1
    )
    {
        var clinic = Guid.NewGuid();
        var settings = new CommunicationSettings(clinic, Now);
        settings.Change(
            true,
            false,
            "Gabinete",
            Confirmation,
            Reminder,
            24,
            Reschedule,
            Cancellation,
            null,
            null,
            Now
        );
        var body =
            "Olá {{nome_paciente}}, {{servico}} a {{data_consulta}} às {{hora_consulta}} com {{profissional}} ({{nome_gabinete}}).";
        var templates = new[] { Confirmation, Reminder, Reschedule, Cancellation }.ToDictionary(
            id => id,
            id => new TemplateFacts(id, "sms", null, body, true)
        );
        return new AppointmentNotificationContext(
            @event,
            new AppointmentFacts(
                Guid.NewGuid(),
                clinic,
                Guid.NewGuid(),
                Guid.NewGuid(),
                startsAt ?? Now.AddDays(3),
                version,
                "Fisioterapia"
            ),
            settings,
            templates,
            new NotificationRecipient("Ana Costa", phone, null, true, smsAllowed, false),
            "Clínica Centro",
            "Dra. Marta",
            TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon"),
            Now,
            sending,
            true,
            true,
            true
        );
    }

    [Fact]
    public void Booking_plans_a_confirmation_now_and_a_reminder_before_the_appointment()
    {
        var context = Context(AppointmentEvent.Booked);
        var plan = AppointmentNotificationPlanner.Plan(context);

        Assert.False(plan.WithdrawPendingMessages);
        Assert.Equal(
            [AppointmentNotificationPlanner.Confirmation, AppointmentNotificationPlanner.Reminder],
            plan.Messages.Select(x => x.MessageType)
        );
        Assert.Equal(Now, plan.Messages[0].NotBefore);
        Assert.Equal(context.Appointment.StartsAt.AddHours(-24), plan.Messages[1].NotBefore);
        var sms = plan.Messages[0];
        Assert.Equal("+351912345678", sms.Recipient);
        Assert.Equal(
            "Olá Ana Costa, Fisioterapia a 04/03/2031 às 09:00 com Dra. Marta (Clinica Centro).",
            sms.Content
        );
        // The inserted clinic name loses its "í"; the "á" the clinic wrote in its template is kept and is outside
        // GSM-7, so the text still goes as UCS-2 (70 per SMS) and these 83 characters cost 2 SMS.
        Assert.Equal(2, sms.Segments);
        Assert.NotEqual(plan.Messages[0].EventKey, plan.Messages[1].EventKey);
    }

    [Fact]
    public void Moving_or_cancelling_withdraws_what_was_planned_and_each_change_has_its_own_event()
    {
        var moved = AppointmentNotificationPlanner.Plan(Context(AppointmentEvent.Rescheduled, version: 2));
        Assert.True(moved.WithdrawPendingMessages);
        Assert.Equal(
            [AppointmentNotificationPlanner.Reschedule, AppointmentNotificationPlanner.Reminder],
            moved.Messages.Select(x => x.MessageType)
        );
        var movedBack = AppointmentNotificationPlanner.Plan(
            Context(AppointmentEvent.Rescheduled, version: 3)
        );
        Assert.Contains(":v3:", movedBack.Messages[0].EventKey);
        Assert.Contains(":v2:", moved.Messages[0].EventKey);

        var cancelled = AppointmentNotificationPlanner.Plan(Context(AppointmentEvent.Cancelled));
        Assert.True(cancelled.WithdrawPendingMessages);
        Assert.Equal(
            [AppointmentNotificationPlanner.Cancellation],
            cancelled.Messages.Select(x => x.MessageType)
        );
    }

    [Fact]
    public void Nothing_is_planned_without_consent_a_usable_number_or_delivery_switched_on()
    {
        Assert.Empty(
            AppointmentNotificationPlanner.Plan(Context(AppointmentEvent.Booked, sending: false)).Messages
        );
        var withoutConsent = AppointmentNotificationPlanner.Plan(
            Context(AppointmentEvent.Booked, smsAllowed: false)
        );
        Assert.Empty(withoutConsent.Messages);
        Assert.All(withoutConsent.Skipped, reason => Assert.Contains("transactional_disabled", reason));
        // A landline without a prefix cannot receive SMS.
        var landline = AppointmentNotificationPlanner.Plan(
            Context(AppointmentEvent.Booked, phone: "212 345 678")
        );
        Assert.Empty(landline.Messages);
        Assert.All(landline.Skipped, reason => Assert.Contains("recipient_missing", reason));
    }

    [Theory]
    [InlineData("912345678", "+351912345678")]
    [InlineData("912 345 678", "+351912345678")]
    [InlineData("+351 912 345 678", "+351912345678")]
    [InlineData("00351912345678", "+351912345678")]
    [InlineData("+34612345678", "+34612345678")]
    [InlineData("212345678", null)]
    [InlineData("91234567", null)]
    [InlineData("9123456789", null)]
    [InlineData("91234567a", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Portuguese_mobiles_are_recognised_without_a_prefix(string? phone, string? expected)
    {
        Assert.Equal(expected, AppointmentNotificationPlanner.InternationalPhone(phone));
    }

    [Fact]
    public void A_local_mobile_gets_the_confirmation_and_the_reminder_at_the_international_number()
    {
        var plan = AppointmentNotificationPlanner.Plan(
            Context(AppointmentEvent.Booked, phone: "912 345 678")
        );
        Assert.Equal(2, plan.Messages.Count);
        Assert.All(plan.Messages, message => Assert.Equal("+351912345678", message.Recipient));
    }

    [Fact]
    public void A_reminder_is_not_planned_when_its_time_has_passed_and_past_appointments_send_nothing()
    {
        var soon = AppointmentNotificationPlanner.Plan(Context(AppointmentEvent.Booked, Now.AddHours(5)));
        Assert.Equal([AppointmentNotificationPlanner.Confirmation], soon.Messages.Select(x => x.MessageType));
        Assert.Contains(soon.Skipped, reason => reason.StartsWith(AppointmentNotificationPlanner.Reminder));
        Assert.Empty(
            AppointmentNotificationPlanner
                .Plan(Context(AppointmentEvent.Cancelled, Now.AddHours(-1)))
                .Messages
        );
    }

    [Theory]
    [InlineData("Gabinete", true)]
    [InlineData("912345678912345", true)]
    [InlineData("Gabinete Centro", false)]
    [InlineData("GabineteCentro", false)]
    public void Sender_follows_the_uSendit_originator_rules(string sender, bool valid)
    {
        var settings = new CommunicationSettings(Guid.NewGuid(), Now);

        void Change()
        {
            settings.Change(true, false, sender, null, null, 24, null, null, null, null, Now);
        }

        if (valid)
        {
            Change();
        }
        else
        {
            Assert.Throws<DomainException>(Change);
        }

        Assert.Throws<DomainException>(() =>
            settings.Change(true, false, null, null, null, 24, null, null, null, null, Now)
        );
        Assert.Throws<DomainException>(() =>
            settings.Change(false, false, null, null, null, 0, null, null, null, null, Now)
        );
    }

    [Fact]
    public void SendMessage_results_map_to_accepted_rejected_or_unknown()
    {
        GatewayResult Map(string body)
        {
            return UsenditSmsGateway.Interpret(UsenditSmsGateway.ParseQueryStringResult(body));
        }

        var guid = Guid.NewGuid();
        var accepted = Map(
            $"""<?xml version="1.0" encoding="utf-8"?><string xmlns="http://api.usendit.pt/v2/">ScheduleStatus=SCHEDULE_OK&amp;EventId=10&amp;CreditsSpent=2&amp;MsgGuid={guid}&amp;ScheduleMessageStatus=SCHEDULED&amp;NumberSMS=2</string>"""
        );
        Assert.Equal(
            (DeliveryOutcome.Accepted, guid.ToString(), 2),
            (accepted.Outcome, accepted.MessageId, accepted.CreditsSpent)
        );
        Assert.Equal(
            DeliveryOutcome.Accepted,
            Map("ScheduleStatus=0&ScheduleMessageStatus=0&CreditsSpent=1").Outcome
        );
        Assert.Equal(
            "usendit_msisdn_invalid",
            Map("ScheduleStatus=SCHEDULE_OK_WARNING&ScheduleMessageStatus=MSISDN_INVALID").ErrorCode
        );
        Assert.Equal(DeliveryOutcome.Rejected, Map("ScheduleStatus=INSUFFICIENT_CREDITS").Outcome);
        Assert.Equal(DeliveryOutcome.Rejected, Map("ScheduleStatus=USER_UNKNOWN").Outcome);
        Assert.Equal(DeliveryOutcome.Unknown, Map("ScheduleStatus=SCHEDULE_ERROR").Outcome);
        Assert.Equal(DeliveryOutcome.Unknown, Map("<html>proxy error</html>").Outcome);
        Assert.Equal(DeliveryOutcome.Unknown, Map("").Outcome);
    }

    [Theory]
    [InlineData("ScheduleStatus=SCHEDULE_OK")]
    [InlineData("ScheduleStatus=unexpected+synthetic+contact")]
    [InlineData("ScheduleStatus=SCHEDULE_OK&ScheduleMessageStatus=unexpected+synthetic+contact")]
    [InlineData("ScheduleStatus=SCHEDULE_OK_WARNING&ScheduleMessageStatus=SCHEDULED")]
    public void SendMessage_without_explicit_acceptance_stays_unknown_with_a_fixed_code(string body)
    {
        var result = UsenditSmsGateway.Interpret(UsenditSmsGateway.ParseQueryStringResult(body));
        Assert.Equal(DeliveryOutcome.Unknown, result.Outcome);
        Assert.Equal("usendit_unknown_status", result.ErrorCode);
    }

    [Fact]
    public void Sms_price_for_a_legacy_large_tariff_retains_the_full_cost()
    {
        var pricing = new SmsPricing(1_431_655_766);
        Assert.Equal(4_294_967_298L, pricing.Credits("351912000000", 3));
    }

    [Fact]
    public async Task Gateway_sends_the_documented_form_and_classifies_transport_failures()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["USendit:Username"] = "platform",
                    ["USendit:Password"] = "secret",
                }
            )
            .Build();
        var id = Guid.NewGuid();
        var submission = new SmsSubmission(id, "+351912345678", "Olá", "Gabinete");

        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                "<string>ScheduleStatus=SCHEDULE_OK&amp;ScheduleMessageStatus=SCHEDULED&amp;CreditsSpent=1</string>"
            ),
        });
        var result = await Gateway(handler, config).SendAsync(submission, default);
        Assert.Equal(DeliveryOutcome.Accepted, result.Outcome);
        Assert.Equal(
            "https://apitest.usendit.pt/v2/remoteusendit.asmx/SendMessage",
            handler.Last!.RequestUri!.ToString()
        );
        var form = await handler.LastBody();
        Assert.Contains("msisdn=351912345678", form);
        Assert.Contains($"partnerEventId={id:N}", form);
        Assert.Contains($"partnerMsgId={id:N}", form);
        Assert.Contains("sender=Gabinete", form);

        Assert.Equal(
            DeliveryOutcome.Unknown,
            (
                await Gateway(
                        new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)),
                        config
                    )
                    .SendAsync(submission, default)
            ).Outcome
        );
        Assert.Equal(
            DeliveryOutcome.Rejected,
            (
                await Gateway(
                        new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)),
                        config
                    )
                    .SendAsync(submission, default)
            ).Outcome
        );
        // Nothing left only when no connection was ever made; a reset may come after the request arrived.
        Assert.Equal(
            DeliveryOutcome.NotAttempted,
            (
                await Gateway(
                        new StubHandler(_ =>
                            throw new HttpRequestException(
                                HttpRequestError.ConnectionError,
                                "refused",
                                new System.Net.Sockets.SocketException(
                                    (int)System.Net.Sockets.SocketError.ConnectionRefused
                                )
                            )
                        ),
                        config
                    )
                    .SendAsync(submission, default)
            ).Outcome
        );
        Assert.Equal(
            DeliveryOutcome.NotAttempted,
            (
                await Gateway(
                        new StubHandler(_ =>
                            throw new HttpRequestException(HttpRequestError.NameResolutionError)
                        ),
                        config
                    )
                    .SendAsync(submission, default)
            ).Outcome
        );
        Assert.Equal(
            DeliveryOutcome.Unknown,
            (
                await Gateway(
                        new StubHandler(_ =>
                            throw new HttpRequestException(
                                HttpRequestError.ConnectionError,
                                "reset",
                                new System.Net.Sockets.SocketException(
                                    (int)System.Net.Sockets.SocketError.ConnectionReset
                                )
                            )
                        ),
                        config
                    )
                    .SendAsync(submission, default)
            ).Outcome
        );
        Assert.Equal(
            DeliveryOutcome.Unknown,
            (
                await Gateway(
                        new StubHandler(_ =>
                            throw new HttpRequestException(HttpRequestError.ConnectionError)
                        ),
                        config
                    )
                    .SendAsync(submission, default)
            ).Outcome
        );
        Assert.Equal(
            DeliveryOutcome.Unknown,
            (
                await Gateway(new StubHandler(_ => throw new TaskCanceledException("timeout")), config)
                    .SendAsync(submission, default)
            ).Outcome
        );
    }

    [Fact]
    public async Task Reconciliation_finds_the_message_by_our_id_and_never_guesses()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["USendit:Username"] = "platform",
                    ["USendit:Password"] = "secret",
                }
            )
            .Build();
        var id = Guid.NewGuid();

        string Events(string status, string inner)
        {
            return $"""<GetPartnerEventsResult xmlns="http://api.usendit.pt/v2/"><PartnerEventsStatus>{status}</PartnerEventsStatus><PartnerEvents>{inner}</PartnerEvents></GetPartnerEventsResult>""";
        }

        async Task<GatewayResult> Reconcile(string body)
        {
            return await Gateway(
                    new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(body),
                    }),
                    config
                )
                .ReconcileAsync(id, default);
        }

        var found = await Reconcile(
            Events(
                "SUCCESS",
                $"<PartnerEvent><PartnerEventId>{id:N}</PartnerEventId><EventId>77</EventId></PartnerEvent>"
            )
        );
        Assert.Equal((DeliveryOutcome.Accepted, "event:77"), (found.Outcome, found.MessageId));
        // No event yet is not proof of no send (spec section 7): it stays unknown and is found on a later query.
        Assert.Equal(DeliveryOutcome.Unknown, (await Reconcile(Events("SUCCESS", ""))).Outcome);
        Assert.Equal(
            DeliveryOutcome.Unknown,
            (
                await Reconcile(
                    Events(
                        "SUCCESS",
                        $"<PartnerEvent><PartnerEventId>{Guid.NewGuid():N}</PartnerEventId><EventId>78</EventId></PartnerEvent>"
                    )
                )
            ).Outcome
        );
        Assert.Equal(
            DeliveryOutcome.Accepted,
            (
                await Reconcile(
                    Events(
                        "SUCCESS",
                        $"<PartnerEvent><PartnerEventId>{id:N}</PartnerEventId><EventId>79</EventId></PartnerEvent>"
                    )
                )
            ).Outcome
        );
        Assert.Equal(DeliveryOutcome.Unknown, (await Reconcile(Events("GENERIC_ERROR", ""))).Outcome);
        Assert.Equal(DeliveryOutcome.Unknown, (await Reconcile("not xml")).Outcome);
    }

    private static UsenditSmsGateway Gateway(StubHandler handler, IConfiguration config)
    {
        return new UsenditSmsGateway(
            new StubFactory(handler),
            config,
            NullLogger<UsenditSmsGateway>.Instance
        );
    }

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            return new HttpClient(handler, false);
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        public HttpRequestMessage? Last { get; private set; }
        private string? body;

        public Task<string> LastBody()
        {
            return Task.FromResult(body ?? "");
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            Last = request;
            body = request.Content is null
                ? null
                : WebUtility.UrlDecode(await request.Content.ReadAsStringAsync(ct));
            return respond(request);
        }
    }
}
