using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Persistence.Postgres;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Availability;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class AvailabilityRepository(ApplicationDbContext db, TimeProvider clock)
    : IAvailabilityRepository
{
    public async Task<AvailabilityView> GetAsync(Guid clinic, Guid practitioner, CancellationToken ct)
    {
        var zone = await ResolveTimeZoneAsync(clinic, practitioner, false, ct);
        var schedule = await db
            .PractitionerAvailability.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == clinic && x.PractitionerId == practitioner, ct);
        return schedule?.ToView() ?? new AvailabilityView(practitioner, zone, false, [], [], 0);
    }

    public async Task<AvailabilityView> UpdateAsync(
        ClinicContext context,
        Guid practitioner,
        AvailabilityDefinition definition,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockClinicAsync(db, context.ClinicId, ct);
        await LockAsync(db, context.ClinicId, practitioner, ct);
        var zone = await ResolveTimeZoneAsync(context.ClinicId, practitioner, true, ct);
        var schedule = await db.PractitionerAvailability.SingleOrDefaultAsync(
            x => x.ClinicId == context.ClinicId && x.PractitionerId == practitioner,
            ct
        );
        if (schedule is null)
        {
            schedule = new PractitionerAvailability(context.ClinicId, practitioner, zone, definition);
            db.PractitionerAvailability.Add(schedule);
        }
        else
        {
            schedule.Apply(zone, definition);
        }

        var now = clock.GetUtcNow();
        db.AuditEntries.Add(
            new AuditEntry(context.ClinicId, context.ActorId, "Availability.Updated", practitioner, now)
        );
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return schedule.ToView();
    }

    // Shared by bookings, reschedules, transitions and availability changes on all API instances.
    public static Task LockAsync(
        ApplicationDbContext db,
        Guid clinic,
        Guid practitioner,
        CancellationToken ct
    )
    {
        return db.Database.AdvisoryLockAsync($"schedule:{clinic}:{practitioner}", ct);
    }

    // Clinic-level protocol shared with time-zone changes: zone updates and every writer that can
    // add a schedule or a future booking take it before reading the zone or checking schedules.
    public static Task LockClinicAsync(ApplicationDbContext db, Guid clinic, CancellationToken ct)
    {
        return db.Database.AdvisoryLockAsync($"clinic-schedule:{clinic}", ct);
    }

    // Global lock order (single source of truth):
    // 0. clinic-schedule:{clinic} — time-zone changes, availability writes and appointment
    //    creation/reschedule that can invalidate the zone-change guard. Acquired after the
    //    idempotent-intention lock and before any practitioner lock.
    // 1. Scheduling/catalogue/privacy:
    //    catalog-type -> practitioner -> service -> equipment -> staff
    //    -> patient (ascending Guid)
    //    -> appointment-notify (ascending AppointmentId)
    //    -> message-privacy (ascending OrganizationId, PatientId)
    //    -> communications.outbox_messages row locks (ascending Id)
    //    -> xd-erasure (ascending OrganizationId, ConnectionId).
    // 2. Cash days (disjoint from scheduling/privacy):
    //    cash-day (ascending DateOnly, e.g. today -> today + 1 when rolling over a closed day).
    // A fixed global order avoids lock cycles across scheduling, catalogue, notifications, privacy and cash operations.
    internal static Task LockServiceAsync(
        ApplicationDbContext db,
        Guid clinic,
        Guid service,
        CancellationToken ct
    )
    {
        return db.Database.AdvisoryLockAsync($"schedule-service:{clinic}:{service}", ct);
    }

    internal static async Task LockEquipmentAsync(
        ApplicationDbContext db,
        Guid clinic,
        Guid? equipment,
        CancellationToken ct
    )
    {
        if (equipment.HasValue)
        {
            await db.Database.AdvisoryLockAsync($"schedule-equipment:{clinic}:{equipment}", ct);
        }
    }

    // Always acquire practitioner/service/equipment/staff before patient, and patient before message-privacy.
    internal static Task LockPatientAsync(
        ApplicationDbContext db,
        Guid clinic,
        Guid patient,
        CancellationToken ct
    )
    {
        return db.Database.AdvisoryLockAsync($"schedule-patient:{patient}", ct);
    }

    // Deterministic Guid order prevents deadlocks when locking two patients (e.g. online duplicate merge).
    internal static async Task LockPatientsAsync(
        ApplicationDbContext db,
        Guid clinic,
        Guid first,
        Guid? second,
        CancellationToken ct
    )
    {
        if (second is not Guid other || other == first)
        {
            await LockPatientAsync(db, clinic, first, ct);
            return;
        }

        if (first.CompareTo(other) < 0)
        {
            await LockPatientAsync(db, clinic, first, ct);
            await LockPatientAsync(db, clinic, other, ct);
        }
        else
        {
            await LockPatientAsync(db, clinic, other, ct);
            await LockPatientAsync(db, clinic, first, ct);
        }
    }

    private async Task<string> ResolveTimeZoneAsync(
        Guid clinic,
        Guid practitioner,
        bool requireActive,
        CancellationToken ct
    )
    {
        return await (
                from p in db.Practitioners.AsNoTracking()
                where p.ClinicId == clinic && p.Id == practitioner && (!requireActive || p.Active)
                from c in db.Clinics.AsNoTracking()
                where c.Id == clinic
                select c.TimeZone
            ).SingleOrDefaultAsync(ct) ?? throw new NotFoundException();
    }

    internal static async Task<bool> IsWithinUsualHoursAsync(
        ApplicationDbContext db,
        Guid clinic,
        Guid practitioner,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken ct
    )
    {
        var schedule = await db
            .PractitionerAvailability.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == clinic && x.PractitionerId == practitioner, ct);
        return schedule is null || schedule.Allows(start, end);
    }
}
