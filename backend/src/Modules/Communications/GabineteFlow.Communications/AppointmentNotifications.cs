using System.Globalization;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Communications;

internal enum AppointmentEvent
{
    /// <summary>Created by the clinic, or an online request accepted by the reception.</summary>
    Booked,
    Rescheduled,
    Cancelled,

    /// <summary>Booked earlier while nothing could be planned (channel not ready yet): only the reminder is still
    /// due; a confirmation now would be late.</summary>
    ReminderMissing,
}

internal sealed record AppointmentFacts(
    Guid AppointmentId,
    Guid ClinicId,
    Guid OrganizationId,
    Guid PatientId,
    DateTimeOffset StartsAt,
    int Version,
    string ServiceName
);

internal sealed record NotificationRecipient(
    string Name,
    string? Phone,
    string? Email,
    bool Active,
    bool TransactionalSmsAllowed,
    bool TransactionalEmailAllowed
);

internal sealed record TemplateFacts(Guid Id, string Channel, string? Subject, string Body, bool Active);

/// <summary>Everything is resolved by the server from its own records; nothing comes from the request.</summary>
internal sealed record AppointmentNotificationContext(
    AppointmentEvent Event,
    AppointmentFacts Appointment,
    CommunicationSettings Settings,
    IReadOnlyDictionary<Guid, TemplateFacts> Templates,
    NotificationRecipient Patient,
    string ClinicName,
    string PractitionerName,
    TimeZoneInfo ClinicTimeZone,
    DateTimeOffset Now,
    bool SendingEnabled,
    bool CommunicationsLicensed,
    bool SmsLicensed = false,
    bool EmailLicensed = false,
    string? ConfirmationLink = null
);

internal sealed record PlannedMessage(
    string Channel,
    string Recipient,
    string RecipientName,
    string? Subject,
    string Content,
    string EventKey,
    string MessageType,
    DateTimeOffset NotBefore,
    Guid TemplateId,
    int Segments
);

/// <summary>Structured denial recorded when a specific transactional notification could not be planned.</summary>
internal sealed record SkippedNotification(string MessageType, string? Channel, string Code);

/// <summary>What an appointment change sends, and why something is not sent (for the log, never the patient).</summary>
internal sealed record NotificationPlan(
    IReadOnlyList<PlannedMessage> Messages,
    bool WithdrawPendingMessages,
    IReadOnlyList<string> Skipped,
    IReadOnlyList<SkippedNotification>? SkippedDetails = null
);

/// <summary>Turns an appointment change into transactional messages. Pure: no database, clock or provider.</summary>
internal static class AppointmentNotificationPlanner
{
    public const string Confirmation = "appointment.confirmation";
    public const string Reminder = "appointment.reminder";
    public const string Reschedule = "appointment.reschedule";
    public const string Cancellation = "appointment.cancellation";

    private const string EmptyMessage = "A mensagem não tem conteúdo após substituir as variáveis.";

    public static NotificationPlan Plan(AppointmentNotificationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var messages = new List<PlannedMessage>();
        var skipped = new List<string>();
        var skippedDetails = new List<SkippedNotification>();
        var appointment = context.Appointment;
        var settings = context.Settings;
        var future = appointment.StartsAt > context.Now;

        void Add(Guid? templateId, string type, DateTimeOffset notBefore)
        {
            if (templateId is not { } id)
            {
                return;
            }

            var channel = context.Templates.TryGetValue(id, out var known) ? known.Channel : null;
            try
            {
                if (Build(context, id, type, notBefore) is { } message)
                {
                    messages.Add(message);
                }
                else
                {
                    skipped.Add($"{type}: {EmptyMessage}");
                    skippedDetails.Add(new SkippedNotification(type, channel, EmptyMessage));
                }
            }
            catch (DomainException ex)
            {
                skipped.Add($"{type}: {ex.Message}");
                var code =
                    !context.Templates.TryGetValue(id, out var current) || !current.Active
                        ? "template_inactive"
                        : ex.Message;
                skippedDetails.Add(new SkippedNotification(type, channel, code));
            }
        }

        switch (context.Event)
        {
            case AppointmentEvent.Booked when future:
                Add(settings.ConfirmationTemplateId, Confirmation, context.Now);
                AddReminder();
                break;
            case AppointmentEvent.Rescheduled when future:
                Add(settings.RescheduleTemplateId, Reschedule, context.Now);
                AddReminder();
                break;
            case AppointmentEvent.ReminderMissing when future:
                AddReminder();
                break;
            case AppointmentEvent.Cancelled when future:
                Add(settings.CancellationTemplateId, Cancellation, context.Now);
                break;
        }

        // A moved or cancelled appointment never receives what was planned for its old time.
        var withdraw = context.Event is AppointmentEvent.Rescheduled or AppointmentEvent.Cancelled;
        return new NotificationPlan(messages, withdraw, skipped, skippedDetails);

        void AddReminder()
        {
            var due = appointment.StartsAt.AddHours(-settings.ReminderHoursBefore);
            if (due > context.Now)
            {
                Add(settings.ReminderTemplateId, Reminder, due);
            }
            else if (settings.ReminderTemplateId is not null)
            {
                skipped.Add($"{Reminder}: a consulta é antes da hora do lembrete.");
            }
        }
    }

    private static PlannedMessage? Build(
        AppointmentNotificationContext context,
        Guid templateId,
        string type,
        DateTimeOffset notBefore
    )
    {
        if (!context.Templates.TryGetValue(templateId, out var template) || !template.Active)
        {
            throw new DomainException("modelo inexistente ou inativo.");
        }

        var channel = template.Channel == "sms" ? CommunicationChannel.Sms : CommunicationChannel.Email;
        var patient = context.Patient;
        var recipient =
            channel == CommunicationChannel.Sms ? InternationalPhone(patient.Phone) : patient.Email?.Trim();

        var decision = CommunicationPolicy.Evaluate(
            new CommunicationPolicyContext(
                channel,
                CommunicationPurpose.Transactional,
                context.SendingEnabled,
                true,
                context.CommunicationsLicensed,
                context.SmsLicensed,
                context.EmailLicensed,
                true,
                context.Settings.ChannelEnabled(channel),
                !string.IsNullOrEmpty(recipient),
                new RecipientPreferences(
                    !patient.Active,
                    new ChannelPreferences(patient.TransactionalSmsAllowed, false),
                    new ChannelPreferences(patient.TransactionalEmailAllowed, false)
                ),
                TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(context.Now, context.ClinicTimeZone).DateTime)
            )
        );
        if (!decision.Allowed)
        {
            throw new DomainException(decision.Code);
        }

        var local = TimeZoneInfo.ConvertTime(context.Appointment.StartsAt, context.ClinicTimeZone);
        var portuguese = CultureInfo.GetCultureInfo("pt-PT");
        var email = channel == CommunicationChannel.Email;

        // The template text is the clinic's choice (its segments are shown when editing it); only the inserted
        // data is adapted, so an accented name never doubles the SMS cost behind the clinic's back.
        string? Data(string? value)
        {
            return email ? value : SmsSegmentEstimator.ToGsm(value);
        }

        var values = new Dictionary<string, string?>
        {
            ["nome_paciente"] = Data(patient.Name),
            ["data_consulta"] = local.ToString("dd/MM/yyyy", portuguese),
            ["hora_consulta"] = local.ToString("HH:mm", portuguese),
            ["profissional"] = Data(context.PractitionerName),
            ["servico"] = Data(context.Appointment.ServiceName),
            ["nome_gabinete"] = Data(context.ClinicName),
            ["link_confirmacao"] = Data(context.ConfirmationLink ?? ""),
        };
        var content = TemplateRenderer.Render(template.Body, values);
        var subject = email ? TemplateRenderer.Render(template.Subject ?? "", values) : null;
        if (string.IsNullOrWhiteSpace(content) || (email && string.IsNullOrWhiteSpace(subject)))
            return null;
        const int maxSubjectLength = 300;
        if (subject is { Length: > maxSubjectLength })
        {
            var end = char.IsHighSurrogate(subject[maxSubjectLength - 1])
                ? maxSubjectLength - 1
                : maxSubjectLength;
            subject = subject[..end];
        }

        var segments = email ? 0 : SmsSegmentEstimator.Estimate(content).Segments;
        // The appointment version makes every change a distinct event: moving A→B→A never collides.
        var key = $"appointment:{context.Appointment.AppointmentId:N}:v{context.Appointment.Version}:{type}";
        return new PlannedMessage(
            template.Channel,
            recipient!,
            patient.Name,
            subject,
            content,
            key,
            type,
            notBefore,
            template.Id,
            segments
        );
    }

    /// <summary>Summarises what the planner and channel readiness decided for a cancel/reschedule event.</summary>
    internal static PlannedNoticeOutcome DescribeOutcome(
        AppointmentEvent @event,
        DateTimeOffset startsAt,
        DateTimeOffset now,
        NotificationPlan plan,
        CommunicationSettings settings,
        IReadOnlyDictionary<Guid, TemplateFacts> templates,
        bool smsReady,
        bool emailReady
    )
    {
        if (startsAt <= now)
        {
            return PlannedNoticeOutcome.None(null, "past_appointment");
        }

        var (targetType, templateId) = @event switch
        {
            AppointmentEvent.Cancelled => (Cancellation, settings.CancellationTemplateId),
            AppointmentEvent.Rescheduled => (Reschedule, settings.RescheduleTemplateId),
            _ => (null, null),
        };
        if (targetType is null)
        {
            return PlannedNoticeOutcome.None(null, "unavailable");
        }

        if (templateId is not { } id || !templates.TryGetValue(id, out var template) || !template.Active)
        {
            return PlannedNoticeOutcome.None(null, "no_template");
        }

        var planned = plan.Messages.FirstOrDefault(m => m.MessageType == targetType);
        if (planned is not null)
        {
            var ready = planned.Channel == "sms" ? smsReady : emailReady;
            return ready
                ? PlannedNoticeOutcome.Scheduled(planned.Channel)
                : PlannedNoticeOutcome.None(
                    planned.Channel,
                    planned.Channel == "sms" ? "sms_disabled" : "email_disabled"
                );
        }

        var skip = plan.SkippedDetails?.FirstOrDefault(s => s.MessageType == targetType);
        return PlannedNoticeOutcome.None(template.Channel, MapReason(template.Channel, skip?.Code));
    }

    private static string MapReason(string channel, string? code)
    {
        return code switch
        {
            "communications_disabled" or "channel_disabled" => channel == "sms"
                ? "sms_disabled"
                : "email_disabled",
            "module_not_licensed" => "not_licensed",
            "recipient_missing" => channel == "sms" ? "no_phone" : "no_email",
            "recipient_opted_out" or "transactional_disabled" => "opted_out",
            "template_inactive" => "no_template",
            _ => "unavailable",
        };
    }

    /// <summary>E.164 ("+351912345678"). Without an international prefix only a Portuguese mobile is recognised
    /// (9 digits starting with 9, the format the clinics and XD store): landlines and anything else are not used.
    /// Gateways derive their own format from this.</summary>
    public static string? InternationalPhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
        {
            return null;
        }

        var value = string.Concat(
            phone.Where(c => !char.IsWhiteSpace(c) && c is not ('-' or '(' or ')' or '.'))
        );
        if (value.StartsWith("00", StringComparison.Ordinal))
        {
            value = value[2..];
        }
        else if (value.StartsWith('+'))
        {
            value = value[1..];
        }
        else if (value.Length == 9 && value[0] == '9')
        {
            value = "351" + value;
        }
        // A Portuguese mobile stored with its country code but without "+" or "00" is still unambiguous.
        else if (!(value.Length == 12 && value.StartsWith("3519", StringComparison.Ordinal)))
        {
            return null;
        }

        return value.Length is >= 8 and <= 15 && value.All(char.IsAsciiDigit) && value[0] != '0'
            ? "+" + value
            : null;
    }
}
