using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Communications;

internal enum DispatchDenialKind
{
    Rejected,
    FailedBeforeRetry,
}

/// <summary>PatientId: identity resolved by the server, so a changed contact cannot dodge the cooldown.
/// CurrentRecipient: set when the patient's contact is no longer the one the message was planned for.</summary>
internal sealed record DispatchContext(
    string? Denied,
    string ClinicName,
    string? SmsSender,
    Guid? PatientId = null,
    string? CurrentRecipient = null,
    string? TimeZone = null,
    DateTimeOffset? RetryDeadline = null,
    string? RetryReason = null,
    DispatchDenialKind DenialKind = DispatchDenialKind.Rejected,
    BirthdayEvidence? Birthday = null
);

internal sealed record BirthdayEvidence(DateOnly? LocalDate, Guid? XdLinkId);

/// <summary>Send-time revalidation of clinic configuration, licence, appointment/birthday state,
/// current patient contact, and communication policy.</summary>
internal static class OutboxDispatchResolver
{
    internal sealed record ResolvedRecipient(
        string? Denied,
        RecipientPreferences Preferences,
        Guid? PatientId = null,
        string? CurrentRecipient = null,
        DateTimeOffset? RetryDeadline = null,
        string? RetryReason = null,
        DispatchDenialKind DenialKind = DispatchDenialKind.Rejected,
        BirthdayEvidence? Birthday = null
    )
    {
        public static ResolvedRecipient Deny(
            string reason,
            DispatchDenialKind kind = DispatchDenialKind.Rejected
        )
        {
            return new ResolvedRecipient(
                reason,
                new RecipientPreferences(
                    false,
                    new ChannelPreferences(false, false),
                    new ChannelPreferences(false, false)
                ),
                DenialKind: kind
            );
        }
    }

    private sealed record BirthdayDateValidation(
        string? Error,
        string? RetryReason,
        DispatchDenialKind DenialKind = DispatchDenialKind.Rejected,
        BirthdayEvidence? Evidence = null
    );

    /// <summary>Rules again at send time: a reminder planned days ago must respect today's settings,
    /// preferences, licence and appointment state.</summary>
    public static async Task<DispatchContext> ResolveAsync(
        IServiceProvider services,
        DbContext db,
        OutboxMessage message,
        DateTimeOffset now,
        bool channelReady,
        CancellationToken ct
    )
    {
        var clinic = await db.Set<Clinic>()
            .AsNoTracking()
            .Where(x => x.Id == message.ClinicId)
            .Select(x => new { x.Name, x.TimeZone })
            .SingleAsync(ct);
        var settings = await db.Set<CommunicationSettings>()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == message.ClinicId, ct);
        var channel = message.Channel == "sms" ? CommunicationChannel.Sms : CommunicationChannel.Email;
        var sender = ResolveSmsSender(services, settings);

        DispatchContext Deny(string code, DispatchDenialKind kind = DispatchDenialKind.Rejected)
        {
            return new DispatchContext(
                code,
                clinic.Name,
                sender,
                TimeZone: clinic.TimeZone,
                DenialKind: kind
            );
        }

        var configDenied = await ValidateChannelConfigurationAsync(
            db,
            message,
            settings,
            channel,
            sender,
            channelReady,
            ct
        );
        if (configDenied is not null)
        {
            return Deny(configDenied);
        }

        var (licensed, channelLicensed) = await ResolveLicensingAsync(services, message, ct);
        var recipient = await ResolveRecipientAsync(
            services,
            db,
            message,
            settings!,
            clinic.TimeZone,
            now,
            channelReady,
            ct
        );
        if (recipient.Denied is not null)
        {
            return Deny(recipient.Denied, recipient.DenialKind);
        }

        var decision = EvaluateSendPolicy(
            message,
            settings!,
            clinic.TimeZone,
            channel,
            licensed,
            channelLicensed,
            recipient.Preferences,
            now
        );
        return decision.Allowed
            ? new DispatchContext(
                null,
                clinic.Name,
                sender,
                recipient.PatientId,
                recipient.CurrentRecipient,
                clinic.TimeZone,
                recipient.RetryDeadline,
                recipient.RetryReason,
                Birthday: recipient.Birthday
            )
            : Deny(decision.Code);
    }

    private static async Task<ResolvedRecipient> ResolveRecipientAsync(
        IServiceProvider services,
        DbContext db,
        OutboxMessage message,
        CommunicationSettings settings,
        string timeZone,
        DateTimeOffset now,
        bool channelReady,
        CancellationToken ct
    )
    {
        // Without a known recipient record nothing is authorized.
        var recipient = new ResolvedRecipient(
            null,
            new RecipientPreferences(
                false,
                new ChannelPreferences(false, false),
                new ChannelPreferences(false, false)
            )
        );
        if (message.AppointmentId is { } appointmentId)
        {
            recipient = await ResolveAppointmentRecipientAsync(db, message, appointmentId, now, ct);
            if (recipient.Denied is not null)
            {
                return recipient;
            }
        }

        if (message.MessageType == BirthdaySchedule.MessageType)
        {
            recipient = await ResolveBirthdayRecipientAsync(
                services,
                db,
                message,
                settings,
                timeZone,
                now,
                channelReady,
                ct
            );
        }

        return recipient;
    }

    private static string? ResolveSmsSender(IServiceProvider services, CommunicationSettings? settings)
    {
        return services.GetService<SmsAccountConfiguration>() is { StoredAccounts: true } accountConfiguration
            ? accountConfiguration["USendit:Sender"]
            : settings?.SmsSender;
    }

    internal const string AutomationDisabledReason = "automação desligada";

    internal static bool UsesAutomationTemplate(OutboxMessage message)
    {
        return message.MessageType
            is AppointmentNotificationPlanner.Confirmation
                or AppointmentNotificationPlanner.Reminder
                or AppointmentNotificationPlanner.Reschedule
                or AppointmentNotificationPlanner.Cancellation;
    }

    internal static bool HasAutomationEnabled(OutboxMessage message, CommunicationSettings settings)
    {
        var selected = message.MessageType switch
        {
            AppointmentNotificationPlanner.Confirmation => settings.ConfirmationTemplateId,
            AppointmentNotificationPlanner.Reminder => settings.ReminderTemplateId,
            AppointmentNotificationPlanner.Reschedule => settings.RescheduleTemplateId,
            AppointmentNotificationPlanner.Cancellation => settings.CancellationTemplateId,
            _ => null,
        };
        return selected is not null;
    }

    private static async Task<string?> ValidateChannelConfigurationAsync(
        DbContext db,
        OutboxMessage message,
        CommunicationSettings? settings,
        CommunicationChannel channel,
        string? sender,
        bool channelReady,
        CancellationToken ct
    )
    {
        if (settings is null)
        {
            return "comunicações não configuradas";
        }

        if (
            message.TemplateId is { } templateId
            && !await db.Set<MessageTemplate>()
                .AnyAsync(
                    x =>
                        x.Id == templateId
                        && x.ClinicId == message.ClinicId
                        && x.Active
                        && x.Channel == message.Channel,
                    ct
                )
        )
        {
            return "modelo removido ou desativado";
        }

        if (UsesAutomationTemplate(message) && !HasAutomationEnabled(message, settings))
        {
            return AutomationDisabledReason;
        }

        if (channelReady && channel == CommunicationChannel.Sms && string.IsNullOrWhiteSpace(sender))
        {
            return "remetente SMS não configurado";
        }

        return null;
    }

    private static async Task<(bool Licensed, bool ChannelLicensed)> ResolveLicensingAsync(
        IServiceProvider services,
        OutboxMessage message,
        CancellationToken ct
    )
    {
        if (services.GetService<ICommunicationsLicensing>() is not { } licensing)
        {
            return (false, false);
        }

        var licensed = await licensing.IsLicensedAsync(message.OrganizationId, ct);
        var channelLicensed = await licensing.IsChannelLicensedAsync(
            message.OrganizationId,
            message.Channel,
            ct
        );
        return (licensed, channelLicensed);
    }

    internal static async Task<ResolvedRecipient> ResolveAppointmentRecipientAsync(
        DbContext db,
        OutboxMessage message,
        Guid appointmentId,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var appointment = await db.Set<Appointment>()
            .AsNoTracking()
            .Where(x =>
                x.Id == appointmentId
                && x.ClinicId == message.ClinicId
                && x.OrganizationId == message.OrganizationId
            )
            .Select(x => new
            {
                x.PatientId,
                x.Status,
                x.StartsAt,
            })
            .SingleOrDefaultAsync(ct);
        if (appointment is null)
        {
            return ResolvedRecipient.Deny("consulta inexistente");
        }

        var retryDeadline = OutboxProcessor.HasMandatorySmsDeadline(message)
            ? appointment.StartsAt
            : (DateTimeOffset?)null;
        if (
            ValidateAppointmentState(message, appointment.Status, appointment.StartsAt, now) is { } stateError
        )
        {
            return ResolvedRecipient.Deny(stateError);
        }

        var recipient = await ResolveAppointmentPatientAsync(db, message, appointment.PatientId, ct);
        return recipient with { RetryDeadline = retryDeadline };
    }

    private static async Task<ResolvedRecipient> ResolveAppointmentPatientAsync(
        DbContext db,
        OutboxMessage message,
        Guid patientId,
        CancellationToken ct
    )
    {
        var patient = await db.Set<Patient>()
            .AsNoTracking()
            .Where(x => x.OrganizationId == message.OrganizationId && x.Id == patientId)
            .Select(x => new
            {
                x.Active,
                x.IsAnonymized,
                x.Phone,
                x.Email,
            })
            .SingleOrDefaultAsync(ct);
        if (patient is null)
        {
            return ResolvedRecipient.Deny("paciente inexistente");
        }

        var (contactError, currentRecipient) = ResolveAppointmentContact(
            message,
            patient.Phone,
            patient.Email
        );
        if (contactError is not null)
        {
            return ResolvedRecipient.Deny(contactError);
        }

        var granted = await ReadRecipientPreferencesAsync(db, message.OrganizationId, patientId, ct);
        // Notices about the patient's own appointment go unless refused; promotion always needs consent.
        var preferences = new RecipientPreferences(
            !patient.Active || patient.IsAnonymized,
            new ChannelPreferences(
                granted?.TransactionalSmsAllowed ?? true,
                granted?.PromotionalSmsConsent ?? false
            ),
            new ChannelPreferences(
                granted?.TransactionalEmailAllowed ?? true,
                granted?.PromotionalEmailConsent ?? false
            )
        );
        return new ResolvedRecipient(null, preferences, patientId, currentRecipient);
    }

    private static string? ValidateAppointmentState(
        OutboxMessage message,
        AppointmentStatus status,
        DateTimeOffset startsAt,
        DateTimeOffset now
    )
    {
        if (message.MessageType == AppointmentNotificationPlanner.Cancellation)
        {
            return null;
        }

        if (startsAt <= now || status is AppointmentStatus.Completed or AppointmentStatus.NoShow)
        {
            return "consulta terminada ou hora da consulta ultrapassada";
        }

        if (status == AppointmentStatus.Cancelled)
        {
            return "consulta cancelada";
        }

        // Rescheduled after this message was planned (even while it was being processed): its text has the
        // old time. The new time has its own messages.
        if (message.AppointmentStartsAt is { } planned && planned != startsAt)
        {
            return "consulta reagendada; mensagem do horário antigo não enviada";
        }

        return null;
    }

    private static (string? Error, string? CurrentRecipient) ResolveAppointmentContact(
        OutboxMessage message,
        string? phone,
        string? email
    )
    {
        try
        {
            // Compared in the format the message was planned with: the record may hold "912345678".
            var current =
                message.Channel == "sms" ? AppointmentNotificationPlanner.InternationalPhone(phone) : email;
            if (string.IsNullOrWhiteSpace(current))
            {
                return ("paciente sem contacto utilizável", null);
            }

            // The former contact never receives it; the text does not depend on the contact.
            var changed =
                RecipientGuard.NormalizeRecipient(message.Channel, current)
                != RecipientGuard.NormalizeRecipient(message.Channel, message.Recipient);
            return (null, changed ? current.Trim() : null);
        }
        catch (ArgumentException)
        {
            return ("contacto do paciente inválido", null);
        }
    }

    private static async Task<ResolvedRecipient> ResolveBirthdayRecipientAsync(
        IServiceProvider services,
        DbContext db,
        OutboxMessage message,
        CommunicationSettings settings,
        string timeZone,
        DateTimeOffset now,
        bool channelReady,
        CancellationToken ct
    )
    {
        var (windowError, birthdayPatient, day, end) = ValidateBirthdayWindow(
            message,
            settings,
            timeZone,
            now
        );
        if (windowError is not null)
        {
            return ResolvedRecipient.Deny(windowError);
        }

        var patient = await db.Set<Patient>()
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.OrganizationId == message.OrganizationId && x.Id == birthdayPatient,
                ct
            );
        if (patient is null || !patient.Active || patient.IsAnonymized)
        {
            return ResolvedRecipient.Deny("paciente inexistente ou inativo");
        }

        var birthDate = await ValidateBirthdayDateAsync(
            services,
            db,
            message,
            patient,
            day,
            channelReady,
            ct
        );
        if (birthDate.Error is not null)
        {
            return ResolvedRecipient.Deny(birthDate.Error, birthDate.DenialKind);
        }

        var recipient = await ResolveBirthdayContactAsync(db, message, patient, ct);
        return recipient with
        {
            RetryDeadline = end,
            RetryReason = birthDate.RetryReason,
            Birthday = birthDate.Evidence,
        };
    }

    internal static async Task<ResolvedRecipient> ResolveBirthdayContactAsync(
        DbContext db,
        OutboxMessage message,
        Patient patient,
        CancellationToken ct
    )
    {
        var (contactError, currentRecipient) = ResolveBirthdayContact(message, patient.Phone);
        if (contactError is not null)
        {
            return ResolvedRecipient.Deny(contactError);
        }

        var granted = await ReadRecipientPreferencesAsync(db, message.OrganizationId, patient.Id, ct);
        // Its own choice, not the campaign consent: only a recorded birthday refusal stops it.
        var preferences = new RecipientPreferences(
            false,
            new ChannelPreferences(false, granted?.BirthdaySmsAllowed ?? true),
            new ChannelPreferences(false, false)
        );
        return new ResolvedRecipient(null, preferences, patient.Id, currentRecipient);
    }

    private static Task<CommunicationPreferences?> ReadRecipientPreferencesAsync(
        DbContext db,
        Guid organizationId,
        Guid patientId,
        CancellationToken ct
    )
    {
        return db.Set<CommunicationPreferences>()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.OrganizationId == organizationId && x.PatientId == patientId, ct);
    }

    private static (string? Error, Guid PatientId, DateOnly Day, DateTimeOffset End) ValidateBirthdayWindow(
        OutboxMessage message,
        CommunicationSettings settings,
        string timeZone,
        DateTimeOffset now
    )
    {
        if (
            !settings.BirthdaySmsEnabled
            || message.BirthdayPatientId is not { } birthdayPatient
            || message.ExpiresAt is not { } end
            || end <= now
        )
        {
            return ("aniversário desligado, inválido ou expirado", Guid.Empty, default, default);
        }

        var window = BirthdaySchedule.Window(now, timeZone);
        if (now < window.Noon || end != window.End)
        {
            return ("fora do dia ou hora do aniversário", Guid.Empty, default, default);
        }

        return (null, birthdayPatient, window.Day, end);
    }

    internal static IQueryable<ExternalCustomerReference> OrderAuthoritativeLinks(
        IQueryable<ExternalCustomerReference> links,
        Guid clinicId,
        Guid patientId,
        Guid? birthdayConnectionId
    )
    {
        // If multiple XD links ever exist for the same clinic and patient when BirthdayConnectionId is unset,
        // pick deterministically the most recently verified link (with Id as a stable tie-breaker).
        return links
            .Where(x =>
                x.ClinicId == clinicId
                && x.PatientId == patientId
                && (birthdayConnectionId == null || x.ConnectionId == birthdayConnectionId)
            )
            .OrderByDescending(x => x.VerifiedAt)
            .ThenByDescending(x => x.Id);
    }

    private static async Task<BirthdayDateValidation> ValidateBirthdayDateAsync(
        IServiceProvider services,
        DbContext db,
        OutboxMessage message,
        Patient patient,
        DateOnly day,
        bool channelReady,
        CancellationToken ct
    )
    {
        var link = await OrderAuthoritativeLinks(
                db.Set<ExternalCustomerReference>().AsNoTracking(),
                message.ClinicId,
                patient.Id,
                message.BirthdayConnectionId
            )
            .FirstOrDefaultAsync(ct);
        if (link is not null)
        {
            // While the SMS channel is down only the external read can wait.
            if (!channelReady)
            {
                return new BirthdayDateValidation(null, null);
            }

            return await ValidateXdBirthdayAsync(services, link, day, ct);
        }

        if (
            message.BirthdayConnectionId is not null
            || await db.Set<ExternalCustomerReference>().AnyAsync(x => x.PatientId == patient.Id, ct)
        )
        {
            return new BirthdayDateValidation("ligação XD alterada ou noutro gabinete", null);
        }

        var error = BirthdayDateError(patient.BirthDate, day);
        return new BirthdayDateValidation(
            error,
            null,
            Evidence: error is null ? new BirthdayEvidence(patient.BirthDate, null) : null
        );
    }

    private static async Task<BirthdayDateValidation> ValidateXdBirthdayAsync(
        IServiceProvider services,
        ExternalCustomerReference link,
        DateOnly day,
        CancellationToken ct
    )
    {
        if (services.GetService<IBirthdaySource>() is not { } birthdaySource)
        {
            return new BirthdayDateValidation("fonte XD indisponível", null);
        }

        BirthdaySourceSnapshot snapshot;
        try
        {
            snapshot = await birthdaySource.ReadAsync(link.ClinicId, [link.CustomerKey], ct);
        }
        catch (XdNotConfiguredException)
        {
            return new BirthdayDateValidation(
                "a ligação XD não está configurada.",
                null,
                DispatchDenialKind.FailedBeforeRetry
            );
        }
        catch (XdUnavailableException)
        {
            return new BirthdayDateValidation(
                null,
                "Não foi possível confirmar o aniversário no XD; nova tentativa automática."
            );
        }

        if (snapshot.ConnectionId != link.ConnectionId)
        {
            return new BirthdayDateValidation("sem ligação XD atual", null);
        }

        var matches = snapshot
            .Customers.Where(x =>
                string.Equals(x.CustomerKey, link.CustomerKey, StringComparison.OrdinalIgnoreCase)
            )
            .ToArray();
        if (matches.Length != 1 || matches[0].CustomerId != link.CustomerId)
        {
            return new BirthdayDateValidation("identidade XD ausente ou ambígua", null);
        }

        var birthDate = matches[0].BirthDate;
        var error = BirthdayDateError(birthDate, day);
        return new BirthdayDateValidation(
            error,
            null,
            Evidence: error is null ? new BirthdayEvidence(null, link.Id) : null
        );
    }

    private static string? BirthdayDateError(DateOnly? birthDate, DateOnly day)
    {
        return birthDate is { } date && BirthdaySchedule.Matches(date, day)
            ? null
            : "sem aniversário válido confirmado na origem da ficha";
    }

    private static (string? Error, string? CurrentRecipient) ResolveBirthdayContact(
        OutboxMessage message,
        string? phone
    )
    {
        try
        {
            var current = AppointmentNotificationPlanner.InternationalPhone(phone);
            var changed =
                RecipientGuard.NormalizeRecipient("sms", current ?? "")
                != RecipientGuard.NormalizeRecipient("sms", message.Recipient);
            return (null, changed ? current : null);
        }
        catch (ArgumentException)
        {
            return ("contacto do paciente inválido", null);
        }
    }

    private static CommunicationPolicyDecision EvaluateSendPolicy(
        OutboxMessage message,
        CommunicationSettings settings,
        string timeZone,
        CommunicationChannel channel,
        bool licensed,
        bool channelLicensed,
        RecipientPreferences preferences,
        DateTimeOffset now
    )
    {
        return CommunicationPolicy.Evaluate(
            new CommunicationPolicyContext(
                channel,
                message.Purpose == "promotional"
                    ? CommunicationPurpose.Promotional
                    : CommunicationPurpose.Transactional,
                true,
                true,
                licensed,
                channelLicensed,
                channelLicensed,
                true,
                settings.ChannelEnabled(channel),
                !string.IsNullOrWhiteSpace(message.Recipient),
                preferences,
                TimeOnly.FromDateTime(
                    TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(timeZone)).DateTime
                ),
                // Quiet hours are labelled "for campaigns"; birthdays keep the mandatory 12:00 send.
                message.Purpose == "promotional"
                && message.MessageType != BirthdaySchedule.MessageType
                    ? settings.QuietHours
                    : null
            )
        );
    }
}
