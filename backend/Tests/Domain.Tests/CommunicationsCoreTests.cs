using GabineteFlow.Communications;
using GabineteFlow.Domain.Exceptions;

namespace Domain.Tests;

public sealed class CommunicationsCoreTests
{
    [Fact]
    public void Portal_budget_halves_both_email_limits_and_preserves_other_limits()
    {
        var limits = new SendLimits(17, 9, 37, 100, 5, TimeSpan.FromMinutes(15));

        var portal = limits.ForPortalEmail();

        Assert.Equal(limits with { EmailsPerOrganizationPerDay = 4, EmailsPlatformPerDay = 50 }, portal);
    }

    [Theory]
    [InlineData((int)AppointmentEvent.Booked, "https://example.test/confirmar/azAZ_-09")]
    [InlineData((int)AppointmentEvent.ReminderMissing, "https://example.test/confirmar/azAZ_-09")]
    [InlineData((int)AppointmentEvent.Booked, null)]
    public void Reminder_renders_the_optional_confirmation_link_unchanged(int eventValue, string? link)
    {
        var plan = PlanReminder((AppointmentEvent)eventValue, "Confirmar {{link_confirmacao}}", link);
        var message = Assert.Single(plan.Messages);
        Assert.Equal($"Confirmar {link}", message.Content);
        Assert.Equal(SmsEncoding.Gsm7, SmsSegmentEstimator.Estimate(message.Content).Encoding);
    }

    [Fact]
    public void Booking_skips_a_link_only_template_without_a_public_confirmation_link()
    {
        var plan = PlanReminder(AppointmentEvent.Booked, "{{link_confirmacao}}", link: null);
        Assert.Empty(plan.Messages);
        Assert.Single(plan.Skipped);
    }

    [Fact]
    public void Email_reminder_bounds_rendered_confirmation_subject()
    {
        var link = "https://example.test/confirmar/" + new string('a', 150);
        var plan = PlanReminder(
            AppointmentEvent.Booked,
            "Confirme a consulta.",
            link,
            subject: "{{link_confirmacao}}{{link_confirmacao}}"
        );

        Assert.Equal((link + link)[..300], Assert.Single(plan.Messages).Subject);
    }

    private static NotificationPlan PlanReminder(
        AppointmentEvent appointmentEvent,
        string body,
        string? link,
        string? subject = null
    )
    {
        var now = new DateTimeOffset(2031, 7, 1, 9, 0, 0, TimeSpan.Zero);
        var clinic = Guid.NewGuid();
        var reminder = Guid.NewGuid();
        var settings = new CommunicationSettings(clinic, now);
        var email = subject is not null;
        settings.Change(!email, email, "Gabinete", null, reminder, 24, null, null, null, null, now);
        var templates = new Dictionary<Guid, TemplateFacts>
        {
            [reminder] = new(reminder, email ? "email" : "sms", subject, body, true),
        };
        var context = new AppointmentNotificationContext(
            appointmentEvent,
            new AppointmentFacts(
                Guid.NewGuid(),
                clinic,
                Guid.NewGuid(),
                Guid.NewGuid(),
                now.AddDays(2),
                1,
                "Consulta"
            ),
            settings,
            templates,
            new NotificationRecipient("Cliente", "+351912345678", "cliente@example.test", true, true, email),
            "Gabinete",
            "Profissional",
            TimeZoneInfo.Utc,
            now,
            SendingEnabled: true,
            CommunicationsLicensed: true,
            SmsLicensed: true,
            EmailLicensed: email,
            ConfirmationLink: link
        );
        return AppointmentNotificationPlanner.Plan(context);
    }

    [Fact]
    public void Template_resolves_existing_variables_without_recursively_interpreting_values()
    {
        var text = TemplateRenderer.Render(
            "Olá {{nome_paciente}}. {{servico}} às {{hora_consulta}}.",
            new Dictionary<string, string?>
            {
                ["nome_paciente"] = "{{servico}}",
                ["servico"] = "Consulta",
                ["hora_consulta"] = "10:00",
            }
        );
        Assert.Equal("Olá {{servico}}. Consulta às 10:00.", text);
    }

    [Theory]
    [InlineData("{{password}}")]
    [InlineData("{{nome_paciente")]
    [InlineData("nome_paciente}}")]
    [InlineData("{{{{nome_paciente}}")]
    [InlineData("{{ nome_paciente }}")]
    [InlineData("{{Nome_Paciente}}")]
    [InlineData("{{}}")]
    public void Template_rejects_unknown_or_malformed_variables(string template)
    {
        Assert.Throws<DomainException>(() => TemplateRenderer.Validate(template));
    }

    [Fact]
    public void Template_validation_does_not_need_patient_data_but_render_requires_values()
    {
        TemplateRenderer.Validate("{{nome_paciente}}: {{data_consulta}}");
        Assert.Throws<DomainException>(() =>
            TemplateRenderer.Render("{{nome_paciente}}", new Dictionary<string, string?>())
        );
        Assert.Throws<DomainException>(() =>
            TemplateRenderer.Render(
                "{{nome_paciente}}",
                new Dictionary<string, string?> { ["nome_paciente"] = " " }
            )
        );
    }

    [Fact]
    public void Html_render_encodes_values_and_keeps_authored_markup_and_plain_sms_values()
    {
        var values = new Dictionary<string, string?> { ["nome_paciente"] = "<script>&\"" };
        Assert.Equal(
            "<p>&lt;script&gt;&amp;&quot;</p>",
            TemplateRenderer.Render("<p>{{nome_paciente}}</p>", values, true)
        );
        Assert.Equal("<script>&\"", TemplateRenderer.Render("{{nome_paciente}}", values));
    }

    [Fact]
    public void Template_expansion_has_a_bound()
    {
        Assert.Throws<DomainException>(() =>
            TemplateRenderer.Render(
                "{{nome_paciente}}{{nome_paciente}}",
                new Dictionary<string, string?> { ["nome_paciente"] = new('a', 11000) }
            )
        );
    }

    [Theory]
    [InlineData('a', 0, (int)SmsEncoding.Gsm7, 0, 0)]
    [InlineData('a', 160, (int)SmsEncoding.Gsm7, 160, 1)]
    [InlineData('a', 161, (int)SmsEncoding.Gsm7, 161, 2)]
    [InlineData('a', 306, (int)SmsEncoding.Gsm7, 306, 2)]
    [InlineData('a', 307, (int)SmsEncoding.Gsm7, 307, 3)]
    [InlineData('€', 80, (int)SmsEncoding.Gsm7, 160, 1)]
    [InlineData('€', 81, (int)SmsEncoding.Gsm7, 162, 2)]
    [InlineData('€', 153, (int)SmsEncoding.Gsm7, 306, 3)]
    [InlineData('ã', 70, (int)SmsEncoding.Ucs2, 70, 1)]
    [InlineData('ã', 71, (int)SmsEncoding.Ucs2, 71, 2)]
    [InlineData('ã', 134, (int)SmsEncoding.Ucs2, 134, 2)]
    [InlineData('ã', 135, (int)SmsEncoding.Ucs2, 135, 3)]
    // The encoding arrives as int: the enum is internal to the module and test methods are public.
    public void Sms_estimates_transport_segments(
        char character,
        int count,
        int encoding,
        int units,
        int segments
    )
    {
        Assert.Equal(
            new SmsEstimate((SmsEncoding)encoding, units, segments),
            SmsSegmentEstimator.Estimate(new string(character, count))
        );
    }

    [Fact]
    public void Sms_counts_extension_symbols_twice_but_unicode_switches_entire_message_to_ucs2()
    {
        Assert.Equal(new SmsEstimate(SmsEncoding.Gsm7, 20, 1), SmsSegmentEstimator.Estimate("\f^{}\\[~]|€"));
        Assert.Equal(
            new SmsEstimate(SmsEncoding.Ucs2, 71, 2),
            SmsSegmentEstimator.Estimate(new string('€', 70) + "ã")
        );
        // "á" is outside the GSM-7 alphabet ("à" is in it): the whole message goes as UCS-2.
        Assert.Equal(SmsEncoding.Ucs2, SmsSegmentEstimator.Estimate("Olá\r\n").Encoding);
        Assert.Equal(SmsEncoding.Gsm7, SmsSegmentEstimator.Estimate("Ate à consulta\r\n").Encoding);
    }

    // Built in code: lone surrogates passed through [InlineData] reach the test as U+FFFD.
    [Fact]
    public void Sms_rejects_supplementary_or_unpaired_surrogates()
    {
        foreach (
            var text in new[]
            {
                "Olá 😀",
                new string('\ud800', 1),
                new string('\udfff', 1),
                "a" + '\udfff' + "b",
            }
        )
        {
            Assert.Throws<DomainException>(() => SmsSegmentEstimator.Estimate(text));
        }
    }

    [Fact]
    public void Global_gate_wins_over_other_checks()
    {
        Assert.Equal(
            "communications_disabled",
            CommunicationPolicy.Evaluate(Eligible() with { SendingEnabled = false, Authorized = false }).Code
        );
    }

    [Fact]
    public void Transactional_permission_never_grants_promotional_consent()
    {
        var context = Eligible() with
        {
            Preferences = new RecipientPreferences(
                false,
                new ChannelPreferences(true, false),
                new ChannelPreferences(false, true)
            ),
        };
        Assert.True(CommunicationPolicy.Evaluate(context).Allowed);
        Assert.Equal(
            "promotional_consent_required",
            CommunicationPolicy.Evaluate(context with { Purpose = CommunicationPurpose.Promotional }).Code
        );
        Assert.Equal(
            "transactional_disabled",
            CommunicationPolicy.Evaluate(context with { Channel = CommunicationChannel.Email }).Code
        );
        Assert.True(
            CommunicationPolicy
                .Evaluate(
                    context with
                    {
                        Channel = CommunicationChannel.Email,
                        Purpose = CommunicationPurpose.Promotional,
                    }
                )
                .Allowed
        );
        Assert.Equal(
            "recipient_opted_out",
            CommunicationPolicy
                .Evaluate(context with { Preferences = context.Preferences with { BlockedAll = true } })
                .Code
        );
    }

    [Fact]
    public void Policy_requires_every_server_gate_and_correct_channel_license()
    {
        var context = Eligible();
        Assert.True(CommunicationPolicy.Evaluate(context).Allowed);
        Assert.False(CommunicationPolicy.Evaluate(context with { OrganizationEnabled = false }).Allowed);
        Assert.False(CommunicationPolicy.Evaluate(context with { CommunicationsLicensed = false }).Allowed);
        Assert.False(CommunicationPolicy.Evaluate(context with { SmsLicensed = false }).Allowed);
        Assert.False(CommunicationPolicy.Evaluate(context with { Authorized = false }).Allowed);
        Assert.False(CommunicationPolicy.Evaluate(context with { ChannelEnabled = false }).Allowed);
        Assert.False(CommunicationPolicy.Evaluate(context with { HasRecipient = false }).Allowed);
        Assert.True(CommunicationPolicy.Evaluate(context with { EmailLicensed = false }).Allowed);
        Assert.False(
            CommunicationPolicy
                .Evaluate(context with { Channel = CommunicationChannel.Email, EmailLicensed = false })
                .Allowed
        );
        Assert.False(
            CommunicationPolicy.Evaluate(context with { Purpose = (CommunicationPurpose)99 }).Allowed
        );
        Assert.False(
            CommunicationPolicy.Evaluate(context with { Channel = (CommunicationChannel)99 }).Allowed
        );
    }

    [Theory]
    [InlineData(21, 59, false)]
    [InlineData(22, 0, true)]
    [InlineData(23, 59, true)]
    [InlineData(0, 0, true)]
    [InlineData(7, 59, true)]
    [InlineData(8, 0, false)]
    public void Quiet_hours_cross_midnight_without_automatic_requeue(int hour, int minute, bool blocked)
    {
        var result = CommunicationPolicy.Evaluate(
            Eligible() with
            {
                QuietHours = new QuietHours(new TimeOnly(22, 0), new TimeOnly(8, 0)),
                LocalTime = new TimeOnly(hour, minute),
            }
        );
        Assert.Equal(!blocked, result.Allowed);
        Assert.Equal(blocked ? "quiet_hours" : "eligible", result.Code);
    }

    [Fact]
    public void Quiet_hours_validate_and_handle_same_day_window()
    {
        Assert.Throws<DomainException>(() => new QuietHours(new TimeOnly(8, 0), new TimeOnly(8, 0)));
        var hours = new QuietHours(new TimeOnly(12, 0), new TimeOnly(14, 0));
        Assert.True(hours.Contains(new TimeOnly(12, 0)));
        Assert.False(hours.Contains(new TimeOnly(14, 0)));
        Assert.False(hours.Contains(new TimeOnly(0, 0)));
    }

    private static CommunicationPolicyContext Eligible()
    {
        return new CommunicationPolicyContext(
            CommunicationChannel.Sms,
            CommunicationPurpose.Transactional,
            true,
            true,
            true,
            true,
            true,
            true,
            true,
            true,
            new RecipientPreferences(
                false,
                new ChannelPreferences(true, true),
                new ChannelPreferences(true, true)
            ),
            new TimeOnly(12, 0)
        );
    }
}
