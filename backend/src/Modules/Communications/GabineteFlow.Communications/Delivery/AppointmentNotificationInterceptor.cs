using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Communications;

/// <summary>Turns appointment changes into outbox messages in the same SaveChanges, so the appointment and its
/// notifications commit or roll back together. The agenda does not know this module exists. No provider is called
/// here: a provider outage never blocks the agenda. With delivery switched off (the default) it does nothing.</summary>
internal sealed class AppointmentNotificationInterceptor(
    IDeliveryGate gate,
    IServiceProvider services,
    TimeProvider clock,
    ILogger<AppointmentNotificationInterceptor> logger,
    AppointmentNotificationOutcome? outcomes = null
) : SaveChangesInterceptor
{
    private bool planning;

    private bool StoredAccounts => services.GetService<SmsAccountConfiguration>()?.StoredAccounts == true;

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default
    )
    {
        if (
            (gate.SendingEnabled || StoredAccounts)
            && !planning
            && eventData.Context is { } db
            && Composed(db)
        )
        {
            planning = true;
            try
            {
                await PlanAsync(db, cancellationToken);
            }
            finally
            {
                planning = false;
            }
        }
        else if (!planning && eventData.Context is { } disabledDb && Composed(disabledDb))
        {
            RecordDisabledOutcomes(disabledDb);
        }

        if (eventData.Context is { } context && Composed(context))
        {
            await CommunicationPrivacyService.ProtectNewMessagesAsync(
                context,
                services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>(),
                cancellationToken
            );
        }

        return result;
    }

    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result
    )
    {
        // The agenda saves asynchronously; a synchronous save of a notifying change would block on I/O.
        if (
            (gate.SendingEnabled || StoredAccounts)
            && eventData.Context is { } db
            && Composed(db)
            && Changes(db).Any()
        )
        {
            throw new InvalidOperationException(
                "Use SaveChangesAsync para alterações de consultas com notificações."
            );
        }

        return result;
    }

    private static bool Composed(DbContext db)
    {
        return db.Model.FindEntityType(typeof(Appointment)) is not null
            && db.Model.FindEntityType(typeof(OutboxMessage)) is not null;
    }

    private async Task PlanAsync(DbContext db, CancellationToken ct)
    {
        var changes = Changes(db).OrderBy(x => x.Appointment.Id).ToList();
        if (changes.Count == 0)
        {
            return;
        }

        if (db.Database.CurrentTransaction is not null)
        {
            // Follow the global lock order (AvailabilityRepository): appointment-notify -> message-privacy -> outbox rows.
            foreach (var (appointment, _) in changes)
            {
                await db.LockAppointmentNotificationsAsync(appointment.Id, ct);
            }

            foreach (
                var key in changes
                    .Select(x => (x.Appointment.OrganizationId, x.Appointment.PatientId))
                    .Distinct()
                    .OrderBy(x => x.OrganizationId)
                    .ThenBy(x => x.PatientId)
            )
            {
                await db.LockPatientMessagesAsync(key.OrganizationId, key.PatientId, ct);
            }
        }

        // A series booking adds every slot in one save: the patient gets one immediate confirmation
        // (for the first session) plus a reminder before each session, not N confirmations at once.
        var confirmationSuppressed = db
            .ChangeTracker.Entries<Appointment>()
            .Where(x => x.State == EntityState.Added)
            .Select(x => x.Entity)
            .Where(a => !a.PendingApproval && a.Status != AppointmentStatus.Cancelled)
            .GroupBy(a => (a.ClinicId, a.PatientId))
            .Where(g => g.Count() > 1)
            .SelectMany(g => g.OrderBy(a => a.StartsAt).ThenBy(a => a.Id).Skip(1).Select(a => a.Id))
            .ToHashSet();

        var now = clock.GetUtcNow();
        foreach (var (appointment, @event) in changes)
        {
            await PlanAppointmentAsync(
                db,
                appointment,
                @event,
                now,
                ct,
                confirmationSuppressed.Contains(appointment.Id)
            );
        }
    }

    private sealed record ChannelReadiness(bool SmsReady, bool EmailReady)
    {
        public bool AnyReady => SmsReady || EmailReady;

        public bool IsReady(string channel)
        {
            return channel == "sms" ? SmsReady : EmailReady;
        }
    }

    private sealed record PatientContactSnapshot(string Name, string? Phone, string? Email, bool Active);

    private sealed record ClinicSnapshot(string Name, string TimeZone);

    private sealed record AppointmentPlanningData(
        CommunicationSettings Settings,
        Dictionary<Guid, TemplateFacts> Templates,
        PatientContactSnapshot Patient,
        CommunicationPreferences? Preferences,
        ClinicSnapshot Clinic,
        string PractitionerName
    );

    /// <summary>Queues what this event of the appointment must send, for the channels that can send now. Also
    /// used by <see cref="ReminderRecovery"/> for appointments booked while nothing could be planned.</summary>
    internal async Task PlanAppointmentAsync(
        DbContext db,
        Appointment appointment,
        AppointmentEvent @event,
        DateTimeOffset now,
        CancellationToken ct,
        bool suppressConfirmation = false
    )
    {
        if (db.Database.CurrentTransaction is not null)
        {
            // Acquire in global lock order before touching outbox rows so withdrawal never deadlocks with erasure.
            await db.LockAppointmentNotificationsAsync(appointment.Id, ct);
            await db.LockPatientMessagesAsync(appointment.OrganizationId, appointment.PatientId, ct);
        }

        // Withdrawals must roll back if the appointment save fails.
        if (@event is AppointmentEvent.Rescheduled or AppointmentEvent.Cancelled)
        {
            if (db.Database.CurrentTransaction is null)
            {
                throw new InvalidOperationException(
                    "A retirada de notificações exige a transação da consulta."
                );
            }

            await WithdrawPendingAsync(db, appointment.Id, ct);
        }

        var readiness = await ResolveChannelReadinessAsync(appointment.OrganizationId, ct);
        var (data, missingReason) = await LoadPlanningDataAsync(db, appointment, ct);
        if (data is null)
        {
            if (@event is AppointmentEvent.Cancelled or AppointmentEvent.Rescheduled)
            {
                var reason =
                    appointment.StartsAt <= now ? "past_appointment" : missingReason ?? "unavailable";
                outcomes?.Record(appointment.Id, @event, PlannedNoticeOutcome.None(null, reason));
            }

            return;
        }

        var plan = AppointmentNotificationPlanner.Plan(
            new AppointmentNotificationContext(
                @event,
                new AppointmentFacts(
                    appointment.Id,
                    appointment.ClinicId,
                    appointment.OrganizationId,
                    appointment.PatientId,
                    appointment.StartsAt,
                    appointment.Version,
                    appointment.ServiceName
                ),
                data.Settings,
                data.Templates,
                new NotificationRecipient(
                    data.Patient.Name,
                    data.Patient.Phone,
                    data.Patient.Email,
                    data.Patient.Active,
                    data.Preferences?.TransactionalSmsAllowed ?? true,
                    data.Preferences?.TransactionalEmailAllowed ?? true
                ),
                data.Clinic.Name,
                data.PractitionerName,
                TimeZoneInfo.FindSystemTimeZoneById(data.Clinic.TimeZone),
                now,
                readiness.AnyReady,
                await LicensedAsync(appointment.OrganizationId, ct),
                await ChannelLicensedAsync(appointment.OrganizationId, "sms", ct),
                await ChannelLicensedAsync(appointment.OrganizationId, "email", ct),
                ConfirmationLink(appointment, now)
            )
        );

        if (suppressConfirmation)
        {
            plan = plan with
            {
                Messages = plan
                    .Messages.Where(m => m.MessageType != AppointmentNotificationPlanner.Confirmation)
                    .ToArray(),
            };
        }

        EnqueuePlannedMessages(db, appointment, plan, readiness);
        if (@event is AppointmentEvent.Cancelled or AppointmentEvent.Rescheduled)
        {
            outcomes?.Record(
                appointment.Id,
                @event,
                AppointmentNotificationPlanner.DescribeOutcome(
                    @event,
                    appointment.StartsAt,
                    now,
                    plan,
                    data.Settings,
                    data.Templates,
                    readiness.SmsReady,
                    readiness.EmailReady
                )
            );
        }
    }

    private void RecordDisabledOutcomes(DbContext db)
    {
        if (outcomes is null)
        {
            return;
        }

        var now = clock.GetUtcNow();
        foreach (var (appointment, @event) in Changes(db))
        {
            if (@event is not (AppointmentEvent.Cancelled or AppointmentEvent.Rescheduled))
            {
                continue;
            }

            var reason = appointment.StartsAt <= now ? "past_appointment" : "sms_disabled";
            outcomes.Record(appointment.Id, @event, PlannedNoticeOutcome.None(null, reason));
        }
    }

    private async Task<ChannelReadiness> ResolveChannelReadinessAsync(
        Guid organizationId,
        CancellationToken ct
    )
    {
        var (smsAvailable, smsAccountSettings) = await TryLoadSmsAccountAsync(organizationId, ct);
        var (emailAvailable, emailAccount) = await TryLoadEmailAccountAsync(organizationId, ct);
        var smsConfiguration = services.GetService<SmsAccountConfiguration>();
        var platformMode = smsConfiguration?.Baseline["Communications:Delivery:Mode"];

        // Readiness is resolved per channel under its own account overlay: a Live SMS account
        // never moves email planning out of the global mode, and an SMS account in Off never
        // blocks email. The overlay lives only for the synchronous readiness check.
        bool ChannelReadyNow(string channel, IReadOnlyDictionary<string, string?>? overlay)
        {
            using var scope = smsConfiguration?.Begin(overlay);
            return gate.ChannelReady(channel);
        }

        var smsReady = smsAvailable && ChannelReadyNow("sms", smsAccountSettings);
        var emailReady =
            emailAvailable && ChannelReadyNow("email", EmailAccountSettings.For(emailAccount, platformMode));
        return new ChannelReadiness(smsReady, emailReady);
    }

    private async Task<(
        bool Available,
        IReadOnlyDictionary<string, string?>? Settings
    )> TryLoadSmsAccountAsync(Guid organizationId, CancellationToken ct)
    {
        try
        {
            if (services.GetService<ISmsAccountSource>() is { } accountSource)
            {
                return (true, await accountSource.LoadAsync(organizationId, ct));
            }

            return (true, null);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Block only SMS (no global fallback); email notifications still plan and SMS reminders recover later.
            logger.LogWarning("Configuração SMS indisponível ao planear notificações; canal SMS bloqueado.");
            return (false, null);
        }
    }

    private async Task<(bool Available, EmailAccount? Account)> TryLoadEmailAccountAsync(
        Guid organizationId,
        CancellationToken ct
    )
    {
        try
        {
            if (services.GetService<IEmailAccountSource>() is { } emailAccountSource)
            {
                return (true, await emailAccountSource.LoadAsync(organizationId, ct));
            }

            return (true, null);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // A stored Resend account that cannot be read blocks email planning for this save; the
            // platform credentials are never substituted silently.
            logger.LogWarning(
                "Configuração Resend indisponível ao planear notificações; canal email bloqueado."
            );
            return (false, null);
        }
    }

    private static async Task<(AppointmentPlanningData? Data, string? MissingReason)> LoadPlanningDataAsync(
        DbContext db,
        Appointment appointment,
        CancellationToken ct
    )
    {
        var settings = await db.Set<CommunicationSettings>()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == appointment.ClinicId, ct);
        if (settings is null)
        {
            return (null, "no_template");
        }

        var templateIds = new[]
        {
            settings.ConfirmationTemplateId,
            settings.ReminderTemplateId,
            settings.RescheduleTemplateId,
            settings.CancellationTemplateId,
        }
            .Where(x => x.HasValue)
            .Select(x => x!.Value)
            .ToArray();
        if (templateIds.Length == 0)
        {
            return (null, "no_template");
        }

        var templates = await db.Set<MessageTemplate>()
            .AsNoTracking()
            .Where(x => x.ClinicId == appointment.ClinicId && templateIds.Contains(x.Id))
            .ToDictionaryAsync(
                x => x.Id,
                x => new TemplateFacts(x.Id, x.Channel, x.Subject, x.Body, x.Active),
                ct
            );
        var patient = await db.Set<Patient>()
            .AsNoTracking()
            .Where(x => x.OrganizationId == appointment.OrganizationId && x.Id == appointment.PatientId)
            .Select(x => new PatientContactSnapshot(x.Name, x.Phone, x.Email, x.Active && !x.IsAnonymized))
            .SingleOrDefaultAsync(ct);
        var preferences = await db.Set<CommunicationPreferences>()
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.OrganizationId == appointment.OrganizationId && x.PatientId == appointment.PatientId,
                ct
            );
        var clinic = await db.Set<Clinic>()
            .AsNoTracking()
            .Where(x => x.Id == appointment.ClinicId)
            .Select(x => new ClinicSnapshot(x.Name, x.TimeZone))
            .SingleAsync(ct);
        var practitioner = await db.Set<Practitioner>()
            .AsNoTracking()
            .Where(x => x.ClinicId == appointment.ClinicId && x.Id == appointment.PractitionerId)
            .Select(x => x.Name)
            .SingleOrDefaultAsync(ct);
        if (patient is null || practitioner is null)
        {
            return (null, "unavailable");
        }

        return (
            new AppointmentPlanningData(settings, templates, patient, preferences, clinic, practitioner),
            null
        );
    }

    private string ConfirmationLink(Appointment appointment, DateTimeOffset now)
    {
        var options = services.GetService<AppointmentConfirmationOptions>();
        if (options?.PublicOrigin is not { } origin || options.TokenFor(appointment, now) is not { } token)
            return "";
        return new Uri(origin, $"/confirmar/{token}").AbsoluteUri;
    }

    private void EnqueuePlannedMessages(
        DbContext db,
        Appointment appointment,
        NotificationPlan plan,
        ChannelReadiness readiness
    )
    {
        if (logger.IsEnabled(LogLevel.Information))
        {
            foreach (var reason in plan.Skipped)
            {
                logger.LogInformation(
                    "Notificação da consulta {Appointment} não planeada: {Reason}",
                    appointment.Id,
                    reason
                );
            }

            foreach (var message in plan.Messages.Where(m => !readiness.IsReady(m.Channel)))
            {
                logger.LogInformation(
                    "Notificação da consulta {Appointment} por {Channel} não planeada: canal por configurar.",
                    appointment.Id,
                    message.Channel
                );
            }
        }

        // Only channels that can actually send get queued: nothing piles up behind a missing credential.
        foreach (var message in plan.Messages.Where(m => readiness.IsReady(m.Channel)))
        {
            if (
                message.Channel == "sms"
                && message.MessageType == AppointmentNotificationPlanner.Reminder
                && RestoredSmsPlanning.Blocks(
                    services.GetService<Microsoft.Extensions.Configuration.IConfiguration>(),
                    message.NotBefore
                )
            )
            {
                if (logger.IsEnabled(LogLevel.Information))
                {
                    logger.LogInformation(
                        "Notificação da consulta {Appointment} não planeada: {Reason}",
                        appointment.Id,
                        RestoredSmsPlanning.Reason
                    );
                }

                continue;
            }

            db.Set<OutboxMessage>()
                .Add(
                    OutboxMessage.Create(
                        appointment.ClinicId,
                        appointment.OrganizationId,
                        message.Channel,
                        message.Recipient,
                        message.RecipientName,
                        message.Subject,
                        message.Content,
                        message.EventKey,
                        message.MessageType,
                        notBefore: message.NotBefore,
                        appointmentId: appointment.Id,
                        templateId: message.TemplateId,
                        segments: message.Segments,
                        appointmentStartsAt: appointment.StartsAt
                    )
                );
        }
    }

    // Resolved only when something is planned, so contexts built outside the API keep working.
    private Task<bool> LicensedAsync(Guid organizationId, CancellationToken ct)
    {
        return services.GetService<ICommunicationsLicensing>() is { } licensing
            ? licensing.IsLicensedAsync(organizationId, ct)
            : Task.FromResult(false);
    }

    private Task<bool> ChannelLicensedAsync(Guid organizationId, string channel, CancellationToken ct)
    {
        return services.GetService<ICommunicationsLicensing>() is { } licensing
            ? licensing.IsChannelLicensedAsync(organizationId, channel, ct)
            : Task.FromResult(false);
    }

    // Messages of the old time or of a cancelled appointment that nobody tried to send yet.
    // Conditional SQL update prevents overwriting rows concurrently claimed or transitioned by OutboxProcessor.
    private static async Task WithdrawPendingAsync(DbContext db, Guid appointmentId, CancellationToken ct)
    {
        const string reason = "Consulta alterada ou cancelada antes do envio.";
        await db.Set<OutboxMessage>()
            .Where(x => x.AppointmentId == appointmentId && x.Status == OutboxMessageStatus.Pending)
            .ExecuteUpdateAsync(
                set =>
                    set.SetProperty(x => x.Status, OutboxMessageStatus.Cancelled)
                        .SetProperty(
                            x => x.LastError,
                            x => x.Recipient.StartsWith(ErasedRecipient.Prefix) ? null : reason
                        ),
                ct
            );
        foreach (
            var tracked in db
                .ChangeTracker.Entries<OutboxMessage>()
                .Where(x =>
                    x.Entity.AppointmentId == appointmentId
                    && x.Entity.Status == OutboxMessageStatus.Pending
                    && x.State != EntityState.Added
                )
                .ToList()
        )
        {
            tracked.State = EntityState.Detached;
        }
    }

    internal static IEnumerable<(Appointment Appointment, AppointmentEvent Event)> Changes(DbContext db)
    {
        foreach (var entry in db.ChangeTracker.Entries<Appointment>())
        {
            var appointment = entry.Entity;
            if (entry.State == EntityState.Added)
            {
                if (!appointment.PendingApproval && appointment.Status != AppointmentStatus.Cancelled)
                {
                    yield return (appointment, AppointmentEvent.Booked);
                }

                continue;
            }

            if (entry.State != EntityState.Modified)
            {
                continue;
            }

            if (
                Changed(entry, nameof(Appointment.Status))
                && appointment.Status == AppointmentStatus.Cancelled
            )
            {
                // Unverified/pending online requests never send cancellation notifications when declined or closed.
                if (entry.Property(nameof(Appointment.PendingApproval)).OriginalValue is not true)
                {
                    yield return (appointment, AppointmentEvent.Cancelled);
                }
            }
            else if (
                Changed(entry, nameof(Appointment.PendingApproval))
                && !appointment.PendingApproval
                && appointment.Status != AppointmentStatus.Cancelled
            )
            {
                yield return (appointment, AppointmentEvent.Booked);
            }
            else if (
                (
                    Changed(entry, nameof(Appointment.StartsAt))
                    || Changed(entry, nameof(Appointment.PractitionerId))
                )
                && appointment.Status != AppointmentStatus.Cancelled
                && !appointment.PendingApproval
            )
            {
                yield return (appointment, AppointmentEvent.Rescheduled);
            }
        }
    }

    private static bool Changed(EntityEntry<Appointment> entry, string property)
    {
        var value = entry.Property(property);
        return value.IsModified && !Equals(value.OriginalValue, value.CurrentValue);
    }
}
