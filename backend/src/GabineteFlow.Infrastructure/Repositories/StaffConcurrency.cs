using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

public static class StaffConcurrency
{
    public static Task LockAsync(
        ApplicationDbContext db,
        Guid organizationId,
        Guid staffId,
        CancellationToken ct
    ) => db.Database.AdvisoryLockAsync($"staff:{organizationId}:{staffId}", ct);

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
            return null;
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
            return null;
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
            throw new ConflictException("O colaborador está inativo.");
        if (!appointment.BlocksPractitioner)
            return;
        var from = appointment.StartsAt;
        var to = appointment.EndsAt;
        var travelFrom = from.AddMinutes(-staff.TransferBufferMinutes);
        var travelTo = to.AddMinutes(staff.TransferBufferMinutes);
        if (
            await db
                .Appointments.AsNoTracking()
                .AnyAsync(
                    x =>
                        x.BlocksPractitioner
                        && !x.PendingApproval
                        && x.Id != appointment.Id
                        && x.StaffOrganizationId == staff.OrganizationId
                        && x.StaffMemberId == staff.Id
                        && (
                            x.Status == AppointmentStatus.Scheduled
                            || x.Status == AppointmentStatus.Confirmed
                            || x.Status == AppointmentStatus.Completed
                        )
                        && x.StartsAt < (x.ClinicId == appointment.ClinicId ? to : travelTo)
                        && x.StartsAt > travelFrom.AddMinutes(-GabineteFlow.Domain.Rules.MaxDurationMinutes)
                        && x.EndsAt > (x.ClinicId == appointment.ClinicId ? from : travelFrom),
                    ct
                )
        )
            throw new ConflictException(
                "O colaborador tem outra marcação ou não dispõe do tempo de deslocação entre gabinetes."
            );
    }
}
