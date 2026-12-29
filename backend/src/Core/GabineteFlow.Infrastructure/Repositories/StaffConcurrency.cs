using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

public static class StaffConcurrency
{
    public static Task LockAsync(
        ApplicationDbContext db,
        Guid organizationId,
        Guid staffId,
        CancellationToken ct
    )
    {
        return db.Database.AdvisoryLockAsync($"staff:{organizationId}:{staffId}", ct);
    }

    // Caller already holds the practitioner lock, preventing the link changing during resolution.
    public static async Task<StaffMember?> ResolveAndLockAsync(
        ApplicationDbContext db,
        Guid clinicId,
        Guid practitionerId,
        CancellationToken ct
    )
    {
        var link = await db
            .PractitionerStaffLinks.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == clinicId && x.PractitionerId == practitionerId, ct);
        if (link is null)
        {
            return null;
        }

        await LockAsync(db, link.OrganizationId, link.StaffMemberId, ct);
        return await db
            .StaffMembers.AsNoTracking()
            .SingleAsync(x => x.OrganizationId == link.OrganizationId && x.Id == link.StaffMemberId, ct);
    }

    // Caller already holds the practitioner lock, preventing the link changing during resolution.
    public static async Task<StaffMember?> ResolveAndLockAsync(
        ApplicationDbContext db,
        Appointment appointment,
        CancellationToken ct
    )
    {
        var staffId = appointment.StaffMemberId;
        var organizationId = appointment.StaffOrganizationId;
        if (!staffId.HasValue)
        {
            var link = await db
                .PractitionerStaffLinks.AsNoTracking()
                .SingleOrDefaultAsync(
                    x => x.ClinicId == appointment.ClinicId && x.PractitionerId == appointment.PractitionerId,
                    ct
                );
            staffId = link?.StaffMemberId;
            organizationId = link?.OrganizationId;
        }

        if (!staffId.HasValue || !organizationId.HasValue)
        {
            return null;
        }

        await LockAsync(db, organizationId.Value, staffId.Value, ct);
        var staff = await db
            .StaffMembers.AsNoTracking()
            .SingleAsync(x => x.OrganizationId == organizationId && x.Id == staffId, ct);
        appointment.AssignStaff(staff.OrganizationId, staff.Id);
        return staff;
    }

    public static async Task EnsureAvailableAsync(
        ApplicationDbContext db,
        Appointment appointment,
        StaffMember staff,
        CancellationToken ct
    )
    {
        if (!staff.Active)
        {
            throw new ConflictException("O colaborador está inativo.");
        }

        if (!appointment.BlocksPractitioner)
        {
            return;
        }

        if (
            await Overlapping(db, staff, appointment.ClinicId, appointment.StartsAt, appointment.EndsAt)
                .AnyAsync(x => x.Id != appointment.Id, ct)
        )
        {
            throw new ConflictException(
                "O colaborador tem outra marcação ou não dispõe do tempo de deslocação entre gabinetes."
            );
        }
    }

    internal static IQueryable<Appointment> Overlapping(
        ApplicationDbContext db,
        StaffMember staff,
        Guid clinic,
        DateTimeOffset from,
        DateTimeOffset to
    )
    {
        var travelFrom = from.AddMinutes(-staff.TransferBufferMinutes);
        var travelTo = to.AddMinutes(staff.TransferBufferMinutes);
        return db
            .Appointments.AsNoTracking()
            .Where(x =>
                x.BlocksPractitioner
                && !x.PendingApproval
                && x.StaffOrganizationId == staff.OrganizationId
                && x.StaffMemberId == staff.Id
                && (
                    x.Status == AppointmentStatus.Scheduled
                    || x.Status == AppointmentStatus.Confirmed
                    || x.Status == AppointmentStatus.Completed
                )
                && x.StartsAt < (x.ClinicId == clinic ? to : travelTo)
                && x.StartsAt > travelFrom.AddMinutes(-Rules.MaxDurationMinutes)
                && x.EndsAt > (x.ClinicId == clinic ? from : travelFrom)
            );
    }

    // Same per-booking rules as EnsureAvailableAsync, evaluated against one batched candidate load:
    // the staff-wide window is a superset of every booking window, and each booking still applies its
    // own clinic/buffer bounds in memory, so semantics stay identical.
    public static async Task EnsureAvailableBatchAsync(
        ApplicationDbContext db,
        IReadOnlyList<Appointment> appointments,
        StaffMember staff,
        CancellationToken ct
    )
    {
        var blocking = appointments
            .Where(a => !a.PendingApproval && a.BlocksPractitioner)
            .OrderBy(a => a.StartsAt)
            .ToList();
        if (blocking.Count == 0)
        {
            return;
        }

        if (!staff.Active)
        {
            throw new ConflictException("O colaborador está inativo.");
        }

        var buffer = staff.TransferBufferMinutes;
        var travelFrom = blocking.Min(a => a.StartsAt).AddMinutes(-buffer);
        var travelTo = blocking.Max(a => a.EndsAt).AddMinutes(buffer);
        var candidates = await db
            .Appointments.AsNoTracking()
            .Where(x =>
                x.BlocksPractitioner
                && !x.PendingApproval
                && x.StaffOrganizationId == staff.OrganizationId
                && x.StaffMemberId == staff.Id
                && (
                    x.Status == AppointmentStatus.Scheduled
                    || x.Status == AppointmentStatus.Confirmed
                    || x.Status == AppointmentStatus.Completed
                )
                && x.StartsAt < travelTo
                && x.StartsAt > travelFrom.AddMinutes(-Rules.MaxDurationMinutes)
                && x.EndsAt > travelFrom
            )
            .OrderBy(x => x.StartsAt)
            .Select(x => new
            {
                x.Id,
                x.ClinicId,
                x.StartsAt,
                x.EndsAt,
            })
            .ToListAsync(ct);
        // Sorted two-pointer sweep: bookings are visited by StartsAt, so bookingTravelFrom is
        // non-decreasing and candidates ending at or before it can never conflict again; within
        // one booking, candidates are sorted by StartsAt so the scan stops at bookingTravelTo.
        var head = 0;
        foreach (var booking in blocking)
        {
            var from = booking.StartsAt;
            var to = booking.EndsAt;
            var bookingTravelFrom = from.AddMinutes(-buffer);
            var bookingTravelTo = to.AddMinutes(buffer);
            while (head < candidates.Count && candidates[head].EndsAt <= bookingTravelFrom)
            {
                head++;
            }

            for (var i = head; i < candidates.Count; i++)
            {
                var x = candidates[i];
                if (x.StartsAt >= bookingTravelTo)
                {
                    break;
                }

                if (
                    x.Id != booking.Id
                    && x.StartsAt < (x.ClinicId == booking.ClinicId ? to : bookingTravelTo)
                    && x.StartsAt > bookingTravelFrom.AddMinutes(-Rules.MaxDurationMinutes)
                    && x.EndsAt > (x.ClinicId == booking.ClinicId ? from : bookingTravelFrom)
                )
                {
                    throw new ConflictException(
                        "O colaborador tem outra marcação ou não dispõe do tempo de deslocação entre gabinetes."
                    );
                }
            }
        }
    }
}
