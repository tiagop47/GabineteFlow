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
    bool EmailLicensed = false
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

/// <summary>What an appointment change sends, and why something is not sent (for the log, never the patient).</summary>
internal sealed record NotificationPlan(
    IReadOnlyList<PlannedMessage> Messages,
    bool WithdrawPendingMessages,
    IReadOnlyList<string> Skipped
);

/// <summary>Turns an appointment change into transactional messages. Pure: no database, clock or provider.</summary>
internal static class AppointmentNotificationPlanner
{
    public const string Confirmation = "appointment.confirmation";
    public const string Reminder = "appointment.reminder";
    public const string Reschedule = "appointment.reschedule";
    public const string Cancellation = "appointment.cancellation";

    public static NotificationPlan Plan(AppointmentNotificationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var messages = new List<PlannedMessage>();
        var skipped = new List<string>();
        var appointment = context.Appointment;
        var settings = context.Settings;
        var future = appointment.StartsAt > context.Now;

        void Add(Guid? templateId, string type, DateTimeOffset notBefore)
        {
            if (templateId is not { } id)
                return;
            try
            {
                messages.Add(Build(context, id, type, notBefore));
            }
            catch (DomainException ex)
            {
                skipped.Add($"{type}: {ex.Message}");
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
        return new NotificationPlan(messages, withdraw, skipped);

        void AddReminder()
        {
            var due = appointment.StartsAt.AddHours(-settings.ReminderHoursBefore);
            if (due > context.Now)
                Add(settings.ReminderTemplateId, Reminder, due);
            else if (settings.ReminderTemplateId is not null)
                skipped.Add($"{Reminder}: a consulta é antes da hora do lembrete.");
        }
    }

    private static PlannedMessage Build(
        AppointmentNotificationContext context,
        Guid templateId,
        string type,
        DateTimeOffset notBefore
    )
    {
        if (!context.Templates.TryGetValue(templateId, out var template) || !template.Active)
            throw new DomainException("modelo inexistente ou inativo.");
        var channel = template.Channel == "sms" ? CommunicationChannel.Sms : CommunicationChannel.Email;
        var patient = context.Patient;
        var recipient =
            channel == CommunicationChannel.Sms ? InternationalPhone(patient.Phone) : patient.Email?.Trim();

        var decision = CommunicationPolicy.Evaluate(
            new CommunicationPolicyContext(
                channel,
                CommunicationPurpose.Transactional,
                context.SendingEnabled,
                OrganizationEnabled: true,
                context.CommunicationsLicensed,
                SmsLicensed: context.SmsLicensed,
                EmailLicensed: context.EmailLicensed,
                Authorized: true,
                context.Settings.ChannelEnabled(channel),
                HasRecipient: !string.IsNullOrEmpty(recipient),
                new RecipientPreferences(
                    BlockedAll: !patient.Active,
                    new ChannelPreferences(patient.TransactionalSmsAllowed, PromotionalConsent: false),
                    new ChannelPreferences(patient.TransactionalEmailAllowed, PromotionalConsent: false)
                ),
                TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(context.Now, context.ClinicTimeZone).DateTime)
            )
        );
        if (!decision.Allowed)
            throw new DomainException(decision.Code);

        var local = TimeZoneInfo.ConvertTime(context.Appointment.StartsAt, context.ClinicTimeZone);
        var portuguese = CultureInfo.GetCultureInfo("pt-PT");
        var email = channel == CommunicationChannel.Email;
        // The template text is the clinic's choice (its segments are shown when editing it); only the inserted
        // data is adapted, so an accented name never doubles the SMS cost behind the clinic's back.
        string? Data(string? value) => email ? value : SmsSegmentEstimator.ToGsm(value);
        var values = new Dictionary<string, string?>
        {
            ["nome_paciente"] = Data(patient.Name),
            ["data_consulta"] = local.ToString("dd/MM/yyyy", portuguese),
            ["hora_consulta"] = local.ToString("HH:mm", portuguese),
            ["profissional"] = Data(context.PractitionerName),
            ["servico"] = Data(context.Appointment.ServiceName),
            ["nome_gabinete"] = Data(context.ClinicName),
        };
        var content = TemplateRenderer.Render(template.Body, values);
        var subject = email ? TemplateRenderer.Render(template.Subject ?? "", values) : null;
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

    /// <summary>E.164 ("+351912345678"). Without an international prefix only a Portuguese mobile is recognised
    /// (9 digits starting with 9, the format the clinics and XD store): landlines and anything else are not used.
    /// Gateways derive their own format from this.</summary>
    public static string? InternationalPhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
            return null;
        var value = string.Concat(
            phone.Where(c => !char.IsWhiteSpace(c) && c is not ('-' or '(' or ')' or '.'))
        );
        if (value.StartsWith("00", StringComparison.Ordinal))
            value = value[2..];
        else if (value.StartsWith('+'))
            value = value[1..];
        else if (value.Length == 9 && value[0] == '9')
            value = "351" + value;
        // A Portuguese mobile stored with its country code but without "+" or "00" is still unambiguous.
        else if (!(value.Length == 12 && value.StartsWith("3519", StringComparison.Ordinal)))
            return null;
        return value.Length is >= 8 and <= 15 && value.All(char.IsAsciiDigit) && value[0] != '0'
            ? "+" + value
            : null;
    }
}
