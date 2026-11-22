using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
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
    ILogger<AppointmentNotificationInterceptor> logger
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
        if (eventData.Context is { } context && Composed(context))
            await CommunicationPrivacyService.ProtectNewMessagesAsync(
                context,
                services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>(),
                cancellationToken
            );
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
            throw new InvalidOperationException(
                "Use SaveChangesAsync para alterações de consultas com notificações."
            );
        return result;
    }

    private static bool Composed(DbContext db) =>
        db.Model.FindEntityType(typeof(Appointment)) is not null
        && db.Model.FindEntityType(typeof(OutboxMessage)) is not null;

    private async Task PlanAsync(DbContext db, CancellationToken ct)
    {
        var changes = Changes(db).OrderBy(x => x.Appointment.Id).ToList();
        if (changes.Count == 0)
            return;
        if (db.Database.CurrentTransaction is not null)
        {
            // Follow the global lock order (AvailabilityRepository): appointment-notify -> message-privacy -> outbox rows.
            foreach (var (appointment, _) in changes)
                await db.LockAppointmentNotificationsAsync(appointment.Id, ct);
            foreach (
                var key in changes
                    .Select(x => (x.Appointment.OrganizationId, x.Appointment.PatientId))
                    .Distinct()
                    .OrderBy(x => x.OrganizationId)
                    .ThenBy(x => x.PatientId)
            )
                await db.LockPatientMessagesAsync(key.OrganizationId, key.PatientId, ct);
        }
        var now = clock.GetUtcNow();
        foreach (var (appointment, @event) in changes)
            await PlanAppointmentAsync(db, appointment, @event, now, ct);
    }

    /// <summary>Queues what this event of the appointment must send, for the channels that can send now. Also
    /// used by <see cref="ReminderRecovery"/> for appointments booked while nothing could be planned.</summary>
    internal async Task PlanAppointmentAsync(
        DbContext db,
        Appointment appointment,
        AppointmentEvent @event,
        DateTimeOffset now,
        CancellationToken ct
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
                throw new InvalidOperationException(
                    "A retirada de notificações exige a transação da consulta."
                );
            await WithdrawPendingAsync(db, appointment.Id, ct);
        }

        IReadOnlyDictionary<string, string?>? accountSettings = null;
        var smsAccountUnavailable = false;
        try
        {
            if (services.GetService<ISmsAccountSource>() is { } accountSource)
                accountSettings = await accountSource.LoadAsync(appointment.OrganizationId, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Block only SMS (no global fallback); email notifications still plan and SMS reminders recover later.
            smsAccountUnavailable = true;
            logger.LogWarning("Configuração SMS indisponível ao planear notificações; canal SMS bloqueado.");
        }
        EmailAccount? emailAccount = null;
        var emailAccountUnavailable = false;
        try
        {
            if (services.GetService<IEmailAccountSource>() is { } emailAccountSource)
                emailAccount = await emailAccountSource.LoadAsync(appointment.OrganizationId, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // A stored Resend account that cannot be read blocks email planning for this save; the
            // platform credentials are never substituted silently.
            emailAccountUnavailable = true;
            logger.LogWarning(
                "Configuração Resend indisponível ao planear notificações; canal email bloqueado."
            );
        }
        var smsConfiguration = services.GetService<SmsAccountConfiguration>();
        var platformMode = smsConfiguration?.Baseline["Communications:Delivery:Mode"];
        // Readiness is resolved per channel under its own account overlay: a Live SMS account
        // never moves email planning out of the global mode, and an SMS account in Off never
        // blocks email. The overlay lives only for the synchronous readiness check.
        bool ChannelReadyNow(string channel)
        {
            var overlay =
                channel == "sms" ? accountSettings : EmailAccountSettings.For(emailAccount, platformMode);
            using var scope = smsConfiguration?.Begin(overlay);
            return gate.ChannelReady(channel);
        }

        var smsReady = !smsAccountUnavailable && ChannelReadyNow("sms");
        var emailReady = !emailAccountUnavailable && ChannelReadyNow("email");
        var sendingEnabled = smsReady || emailReady;

        var settings = await db.Set<CommunicationSettings>()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == appointment.ClinicId, ct);
        if (settings is null)
            return;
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
            return;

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
            .Select(x => new
            {
                x.Name,
                x.Phone,
                x.Email,
                x.Active,
            })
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
            .Select(x => new { x.Name, x.TimeZone })
            .SingleAsync(ct);
        var practitioner = await db.Set<Practitioner>()
            .AsNoTracking()
            .Where(x => x.ClinicId == appointment.ClinicId && x.Id == appointment.PractitionerId)
            .Select(x => x.Name)
            .SingleOrDefaultAsync(ct);
        if (patient is null || practitioner is null)
            return;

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
                settings,
                templates,
                new NotificationRecipient(
                    patient.Name,
                    patient.Phone,
                    patient.Email,
                    patient.Active,
                    preferences?.TransactionalSmsAllowed ?? true,
                    preferences?.TransactionalEmailAllowed ?? true
                ),
                clinic.Name,
                practitioner,
                TimeZoneInfo.FindSystemTimeZoneById(clinic.TimeZone),
                now,
                sendingEnabled,
                await LicensedAsync(appointment.OrganizationId, ct),
                await ChannelLicensedAsync(appointment.OrganizationId, "sms", ct),
                await ChannelLicensedAsync(appointment.OrganizationId, "email", ct)
            )
        );

        bool ChannelReady(string channel) => channel == "sms" ? smsReady : emailReady;

        foreach (var reason in plan.Skipped)
            logger.LogInformation(
                "Notificação da consulta {Appointment} não planeada: {Reason}",
                appointment.Id,
                reason
            );
        foreach (var message in plan.Messages.Where(m => !ChannelReady(m.Channel)))
            logger.LogInformation(
                "Notificação da consulta {Appointment} por {Channel} não planeada: canal por configurar.",
                appointment.Id,
                message.Channel
            );
        // Only channels that can actually send get queued: nothing piles up behind a missing credential.
        foreach (var message in plan.Messages.Where(m => ChannelReady(m.Channel)))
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

    // Resolved only when something is planned, so contexts built outside the API keep working.
    private Task<bool> LicensedAsync(Guid organizationId, CancellationToken ct) =>
        services.GetService<ICommunicationsLicensing>() is { } licensing
            ? licensing.IsLicensedAsync(organizationId, ct)
            : Task.FromResult(false);

    private Task<bool> ChannelLicensedAsync(Guid organizationId, string channel, CancellationToken ct) =>
        services.GetService<ICommunicationsLicensing>() is { } licensing
            ? licensing.IsChannelLicensedAsync(organizationId, channel, ct)
            : Task.FromResult(false);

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
            tracked.State = EntityState.Detached;
    }

    internal static IEnumerable<(Appointment Appointment, AppointmentEvent Event)> Changes(DbContext db)
    {
        foreach (var entry in db.ChangeTracker.Entries<Appointment>())
        {
            var appointment = entry.Entity;
            if (entry.State == EntityState.Added)
            {
                if (!appointment.PendingApproval && appointment.Status != AppointmentStatus.Cancelled)
                    yield return (appointment, AppointmentEvent.Booked);
                continue;
            }
            if (entry.State != EntityState.Modified)
                continue;
            if (
                Changed(entry, nameof(Appointment.Status))
                && appointment.Status == AppointmentStatus.Cancelled
            )
            {
                // Unverified/pending online requests never send cancellation notifications when declined or closed.
                if (entry.Property(nameof(Appointment.PendingApproval)).OriginalValue is not true)
                    yield return (appointment, AppointmentEvent.Cancelled);
            }
            else if (
                Changed(entry, nameof(Appointment.PendingApproval))
                && !appointment.PendingApproval
                && appointment.Status != AppointmentStatus.Cancelled
            )
                yield return (appointment, AppointmentEvent.Booked);
            else if (
                Changed(entry, nameof(Appointment.StartsAt))
                && appointment.Status != AppointmentStatus.Cancelled
                && !appointment.PendingApproval
            )
                yield return (appointment, AppointmentEvent.Rescheduled);
        }
    }

    private static bool Changed(EntityEntry<Appointment> entry, string property)
    {
        var value = entry.Property(property);
        return value.IsModified && !Equals(value.OriginalValue, value.CurrentValue);
    }
}
