using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Communications;

/// <summary>Plans the reminder of future appointments that have none for their current time: booked while the
/// channel was not ready yet (gateway configured later), or moved inside the old reminder's window. Goes through
/// the same planner as a booking, so preferences, licence, readiness and the reminder hour apply; never plans a
/// confirmation or a reminder whose hour has passed. Idempotent: the unique event key of each reminder and the
/// existence check below mean one reminder per appointment time, also with several instances.</summary>
internal sealed class ReminderRecovery(
    IServiceScopeFactory scopes,
    IDeliveryGate gate,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<ReminderRecovery> logger
) : BackgroundService
{
    private const int Batch = 200;

    private sealed record Candidate(Guid Id, Guid OrganizationId, DateTimeOffset StartsAt);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var configuredMinutes = configuration["Communications:ReminderRecoveryMinutes"];
        if (!int.TryParse(configuredMinutes, out var minutes) || minutes is < 1 or > 71582)
        {
            minutes = 15;
            if (configuredMinutes is not null)
            {
                logger.LogWarning(
                    "Communications:ReminderRecoveryMinutes invalid; using {Minutes} minutes.",
                    minutes
                );
            }
        }

        var interval = TimeSpan.FromMinutes(minutes);
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), clock, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var planned = await RunOnceAsync(stoppingToken);
                    if (planned > 0 && logger.IsEnabled(LogLevel.Information))
                    {
                        logger.LogInformation("Lembretes recuperados: {Count}.", planned);
                    }
                }
                catch (Exception ex)
                    when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    // Type and code only: planner and database errors may quote patient contacts.
                    var (errorType, errorCode) = OutboxProcessor.DescribeFailure(ex);
                    logger.LogError(
                        "Recuperação de lembretes falhou ({ErrorType}, {ErrorCode}); nova tentativa no próximo ciclo.",
                        errorType,
                        errorCode
                    );
                }

                await Task.Delay(interval, clock, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    /// <summary>One pass over every organization; returns how many appointments got a reminder queued.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        if (!gate.SendingEnabled && configuration is not SmsAccountConfiguration { StoredAccounts: true })
        {
            return 0;
        }

        var planned = 0;
        Candidate? after = null;
        while (true)
        {
            var page = await CandidatesAsync(after, ct);
            foreach (var candidate in page)
            {
                if (await PlanAsync(candidate, ct))
                {
                    planned++;
                }
            }

            if (page.Count < Batch)
            {
                return planned;
            }

            // Start and id together: appointments at the same time on a page boundary are not skipped.
            after = page[^1];
        }
    }

    internal async Task<IReadOnlyList<Guid>> CandidateIdsAsync(CancellationToken ct)
    {
        return (await CandidatesAsync(null, ct)).Select(x => x.Id).ToList();
    }

    // System scope (no request): reads across organizations, in pages ordered by start.
    private async Task<IReadOnlyList<Candidate>> CandidatesAsync(Candidate? after, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ICommunicationsDatabase>().Context;
        var now = clock.GetUtcNow();
        var start = after?.StartsAt ?? now;
        var id = after?.Id ?? Guid.Empty;

        var query = db.Set<Appointment>().AsNoTracking();
        query = FilterUpcomingAfterCursor(query, now, start, id);
        query = FilterEligibleForReminder(query, db, now);

        return await query
            .OrderBy(x => x.StartsAt)
            .ThenBy(x => x.Id)
            .Take(Batch)
            .Select(x => new Candidate(x.Id, x.OrganizationId, x.StartsAt))
            .ToListAsync(ct);
    }

    private static IQueryable<Appointment> FilterUpcomingAfterCursor(
        IQueryable<Appointment> query,
        DateTimeOffset now,
        DateTimeOffset start,
        Guid id
    )
    {
        return query.Where(appointment =>
            appointment.StartsAt > now
            && (
                appointment.StartsAt > start
                || (appointment.StartsAt == start && appointment.Id.CompareTo(id) > 0)
            )
            && (
                appointment.Status == AppointmentStatus.Scheduled
                || appointment.Status == AppointmentStatus.Confirmed
            )
            && !appointment.PendingApproval
        );
    }

    private static IQueryable<Appointment> FilterEligibleForReminder(
        IQueryable<Appointment> query,
        DbContext db,
        DateTimeOffset now
    )
    {
        // Push the ReminderHoursBefore window and channel-specific refusal into SQL so un-planable
        // appointments never re-enter the lock/decrypt loop every recovery cycle.
        return query.Where(appointment =>
            db.Set<CommunicationSettings>()
                .Any(settings =>
                    settings.ClinicId == appointment.ClinicId
                    && settings.ReminderTemplateId != null
                    && appointment.StartsAt > now.AddHours(settings.ReminderHoursBefore)
                    && db.Set<MessageTemplate>()
                        .Any(template =>
                            template.ClinicId == settings.ClinicId
                            && template.Id == settings.ReminderTemplateId.Value
                            && template.Active
                            && (
                                (template.Channel == "sms" && settings.SmsEnabled)
                                || (template.Channel == "email" && settings.EmailEnabled)
                            )
                            && !db.Set<OutboxMessage>()
                                .Any(
                                    (OutboxMessage m) =>
                                        m.AppointmentId == appointment.Id
                                        && m.MessageType == AppointmentNotificationPlanner.Reminder
                                        && m.Channel == template.Channel
                                        && m.Status != OutboxMessageStatus.Cancelled
                                        && (
                                            m.AppointmentStartsAt == null
                                            || m.AppointmentStartsAt == appointment.StartsAt
                                        )
                                )
                            && !db.Set<CommunicationPreferences>()
                                .Any(
                                    (CommunicationPreferences p) =>
                                        p.OrganizationId == appointment.OrganizationId
                                        && p.PatientId == appointment.PatientId
                                        && (
                                            (template.Channel == "sms" && !p.TransactionalSmsAllowed)
                                            || (template.Channel == "email" && !p.TransactionalEmailAllowed)
                                        )
                                )
                            && db.Set<Patient>()
                                .Any(
                                    (Patient patient) =>
                                        patient.OrganizationId == appointment.OrganizationId
                                        && patient.Id == appointment.PatientId
                                        && patient.Active
                                        && !patient.IsAnonymized
                                        && (
                                            (
                                                template.Channel == "sms"
                                                && patient.Phone != null
                                                && patient.Phone != ""
                                            )
                                            || (
                                                template.Channel == "email"
                                                && patient.Email != null
                                                && patient.Email != ""
                                            )
                                        )
                                )
                        )
                )
        );
    }

    private async Task<bool> PlanAsync(Candidate candidate, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<ICommunicationsDatabase>().Context;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Serialize concurrent recovery workers and appointment mutations for the same appointment,
        // so an intermediate Version increment (e.g. Confirmed) never produces two reminders for the same slot.
        await db.LockAppointmentNotificationsAsync(candidate.Id, ct);

        var appointment = await db.Set<Appointment>()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == candidate.Id, ct);
        if (!IsRecoverableAppointment(appointment, candidate.StartsAt))
        {
            return false;
        }

        var reminderChannel = await FindActiveReminderChannelAsync(db, appointment!.ClinicId, ct);
        if (reminderChannel is null)
        {
            return false;
        }

        if (await HasExistingReminderAsync(db, appointment, reminderChannel, ct))
        {
            return false;
        }

        await services
            .GetRequiredService<AppointmentNotificationInterceptor>()
            .PlanAppointmentAsync(db, appointment, AppointmentEvent.ReminderMissing, clock.GetUtcNow(), ct);
        if (!db.ChangeTracker.Entries<OutboxMessage>().Any(x => x.State == EntityState.Added))
        {
            return false;
        }

        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            // Another instance (or a booking) queued this reminder first: the unique event key kept one.
            return false;
        }
    }

    private static bool IsRecoverableAppointment(Appointment? appointment, DateTimeOffset expectedStart)
    {
        return appointment is not null
            && appointment.StartsAt == expectedStart
            && !appointment.PendingApproval
            && appointment.Status is AppointmentStatus.Scheduled or AppointmentStatus.Confirmed;
    }

    internal static Task<string?> FindActiveReminderChannelAsync(
        DbContext db,
        Guid clinicId,
        CancellationToken ct
    )
    {
        return (
            from settings in db.Set<CommunicationSettings>().AsNoTracking()
            where settings.ClinicId == clinicId && settings.ReminderTemplateId != null
            join template in db.Set<MessageTemplate>().AsNoTracking()
                on new { settings.ClinicId, Id = settings.ReminderTemplateId!.Value } equals new
                {
                    template.ClinicId,
                    template.Id,
                }
            where
                template.Active
                && (
                    (template.Channel == "sms" && settings.SmsEnabled)
                    || (template.Channel == "email" && settings.EmailEnabled)
                )
            select template.Channel
        ).SingleOrDefaultAsync(ct);
    }

    private static Task<bool> HasExistingReminderAsync(
        DbContext db,
        Appointment appointment,
        string reminderChannel,
        CancellationToken ct
    )
    {
        return db.Set<OutboxMessage>()
            .AsNoTracking()
            .AnyAsync(
                m =>
                    m.AppointmentId == appointment.Id
                    && m.MessageType == AppointmentNotificationPlanner.Reminder
                    && m.Channel == reminderChannel
                    && m.Status != OutboxMessageStatus.Cancelled
                    && (m.AppointmentStartsAt == null || m.AppointmentStartsAt == appointment.StartsAt),
                ct
            );
    }
}
