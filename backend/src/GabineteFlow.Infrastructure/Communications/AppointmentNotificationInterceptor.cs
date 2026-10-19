using GabineteFlow.Application.Abstractions;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Infrastructure.Communications;

/// <summary>Turns appointment changes into outbox messages in the same SaveChanges, so the appointment and its
/// notifications commit or roll back together. No provider is called here: a provider outage can never block the
/// agenda. With delivery switched off (the default) it does nothing at all.</summary>
public sealed class AppointmentNotificationInterceptor(
    IDeliveryGate gate,
    IServiceProvider services,
    TimeProvider clock,
    ILogger<AppointmentNotificationInterceptor> logger
) : SaveChangesInterceptor
{
    private bool planning;

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default
    )
    {
        if (gate.SendingEnabled && !planning && eventData.Context is ApplicationDbContext db)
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
        return result;
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        // The agenda saves asynchronously; a synchronous save of a notifying change would block on I/O.
        if (gate.SendingEnabled && eventData.Context is ApplicationDbContext db
            && Changes(db).Any())
            throw new InvalidOperationException("Use SaveChangesAsync para alterações de consultas com notificações.");
        return result;
    }

    private async Task PlanAsync(ApplicationDbContext db, CancellationToken ct)
    {
        var changes = Changes(db).ToList();
        if (changes.Count == 0)
            return;
        var now = clock.GetUtcNow();
        foreach (var (appointment, @event) in changes)
        {
            if (@event is AppointmentEvent.Rescheduled or AppointmentEvent.Cancelled)
                await WithdrawPendingAsync(db, appointment.Id, ct);

            var settings = await db.CommunicationSettings.AsNoTracking()
                .SingleOrDefaultAsync(x => x.ClinicId == appointment.ClinicId, ct);
            if (settings is null)
                continue;
            var templateIds = new[]
            {
                settings.ConfirmationTemplateId, settings.ReminderTemplateId,
                settings.RescheduleTemplateId, settings.CancellationTemplateId,
            }.Where(x => x.HasValue).Select(x => x!.Value).ToArray();
            if (templateIds.Length == 0)
                continue;

            var templates = await db.MessageTemplates.AsNoTracking()
                .Where(x => x.ClinicId == appointment.ClinicId && templateIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => new TemplateFacts(x.Id, x.Channel, x.Subject, x.Body, x.Active), ct);
            var patient = await db.Patients.AsNoTracking()
                .Where(x => x.OrganizationId == appointment.OrganizationId && x.Id == appointment.PatientId)
                .Select(x => new NotificationRecipient(x.Name, x.Phone, x.Email, x.Active,
                    x.TransactionalSmsAllowed, x.TransactionalEmailAllowed))
                .SingleOrDefaultAsync(ct);
            var clinic = await db.Clinics.AsNoTracking().Where(x => x.Id == appointment.ClinicId)
                .Select(x => new { x.Name, x.TimeZone }).SingleAsync(ct);
            var practitioner = await db.Practitioners.AsNoTracking()
                .Where(x => x.ClinicId == appointment.ClinicId && x.Id == appointment.PractitionerId)
                .Select(x => x.Name).SingleOrDefaultAsync(ct);
            if (patient is null || practitioner is null)
                continue;

            var plan = AppointmentNotificationPlanner.Plan(new AppointmentNotificationContext(
                @event,
                new AppointmentFacts(appointment.Id, appointment.ClinicId, appointment.OrganizationId, appointment.PatientId,
                    appointment.StartsAt, appointment.Version, appointment.ServiceName),
                settings,
                templates,
                patient,
                clinic.Name,
                practitioner,
                TimeZoneInfo.FindSystemTimeZoneById(clinic.TimeZone),
                now,
                gate.SendingEnabled,
                await Licensed(appointment.OrganizationId, ct)));

            foreach (var reason in plan.Skipped)
                logger.LogInformation("Notificação da consulta {Appointment} não planeada: {Reason}", appointment.Id, reason);
            foreach (var message in plan.Messages)
                db.OutboxMessages.Add(OutboxMessage.Create(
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
                    segments: message.Segments));
        }
    }

    // Resolved only when something is planned, so contexts built outside the API keep working.
    private Task<bool> Licensed(Guid organizationId, CancellationToken ct) =>
        services.GetService(typeof(IOrganizationModules)) is IOrganizationModules modules
            ? modules.HasModuleAsync(organizationId, "Communications", ct)
            : Task.FromResult(false);

    // Messages of the old time or of a cancelled appointment that nobody tried to send yet.
    private static async Task WithdrawPendingAsync(ApplicationDbContext db, Guid appointmentId, CancellationToken ct)
    {
        var pending = await db.OutboxMessages
            .Where(x => x.AppointmentId == appointmentId && x.Status == OutboxMessageStatus.Pending)
            .ToListAsync(ct);
        foreach (var message in pending)
            message.Cancel("Consulta alterada ou cancelada antes do envio.");
    }

    private static IEnumerable<(Appointment Appointment, AppointmentEvent Event)> Changes(ApplicationDbContext db)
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
            if (Changed(entry, nameof(Appointment.Status)) && appointment.Status == AppointmentStatus.Cancelled)
                yield return (appointment, AppointmentEvent.Cancelled);
            else if (Changed(entry, nameof(Appointment.PendingApproval)) && !appointment.PendingApproval
                     && appointment.Status != AppointmentStatus.Cancelled)
                yield return (appointment, AppointmentEvent.Booked);
            else if (Changed(entry, nameof(Appointment.StartsAt)) && appointment.Status != AppointmentStatus.Cancelled
                     && !appointment.PendingApproval)
                yield return (appointment, AppointmentEvent.Rescheduled);
        }
    }

    private static bool Changed(EntityEntry<Appointment> entry, string property)
    {
        var value = entry.Property(property);
        return value.IsModified && !Equals(value.OriginalValue, value.CurrentValue);
    }
}
