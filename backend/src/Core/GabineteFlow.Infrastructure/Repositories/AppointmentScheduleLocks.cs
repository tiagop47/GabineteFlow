using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

internal enum AppointmentScheduleOperation
{
    Update,
    ProposeOrAccept,
    DeclineProposal,
}

internal static class AppointmentScheduleLocks
{
    internal static async Task<(Appointment Appointment, StaffMember? Staff)> AcquireAsync(
        ApplicationDbContext db,
        Guid clinic,
        IQueryable<Appointment> appointments,
        AppointmentScheduleOperation operation,
        CancellationToken ct,
        int? expectedVersion = null
    )
    {
        var practitioner = await LockScheduleResourcesAsync(db, clinic, appointments, operation, ct);
        StaffMember? staff = null;
        if (operation == AppointmentScheduleOperation.ProposeOrAccept)
        {
            staff = await StaffConcurrency.ResolveAndLockAsync(db, clinic, practitioner, ct);
        }

        // Approval can replace the patient while we wait for the practitioner lock.
        // Anonymization takes the patient lock before writing appointment rows.
        var appointment = await appointments.SingleOrDefaultAsync(ct) ?? throw new NotFoundException();
        if (operation == AppointmentScheduleOperation.Update)
        {
            if (appointment.Version != expectedVersion)
            {
                throw new StaleVersionException();
            }

            staff = await StaffConcurrency.ResolveAndLockAsync(db, appointment, ct);
        }

        await AvailabilityRepository.LockPatientAsync(db, clinic, appointment.PatientId, ct);
        return (appointment, staff);
    }

    internal static async Task<(
        Appointment Appointment,
        StaffMember? CurrentStaff,
        StaffMember? TargetStaff
    )> AcquireForRescheduleAsync(
        ApplicationDbContext db,
        Guid clinic,
        IQueryable<Appointment> appointments,
        int expectedVersion,
        Guid? targetPractitionerId,
        CancellationToken ct
    )
    {
        var resources =
            await appointments.Select(x => new { x.PractitionerId, x.EquipmentId }).SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();

        // Global lock order: practitioner(s) -> equipment -> staff(s) -> patient.
        await LockPractitionersAsync(db, clinic, resources.PractitionerId, targetPractitionerId, ct);
        await AvailabilityRepository.LockEquipmentAsync(db, clinic, resources.EquipmentId, ct);

        var appointment = await appointments.SingleOrDefaultAsync(ct) ?? throw new NotFoundException();
        if (appointment.Version != expectedVersion)
        {
            throw new StaleVersionException();
        }

        var changingPractitioner =
            targetPractitionerId is Guid nextId && nextId != appointment.PractitionerId;
        var currentKey = await ResolveStaffKeyAsync(db, appointment, ct);
        var targetKey = changingPractitioner
            ? await ResolvePractitionerStaffKeyAsync(db, clinic, targetPractitionerId!.Value, ct)
            : null;
        await LockStaffKeysAsync(db, currentKey, targetKey, ct);

        var currentStaff = await LoadStaffAsync(db, currentKey, ct);
        if (!changingPractitioner && currentStaff is not null && !appointment.StaffMemberId.HasValue)
        {
            appointment.AssignStaff(currentStaff.OrganizationId, currentStaff.Id);
        }

        var targetStaff = changingPractitioner ? await LoadStaffAsync(db, targetKey, ct) : null;

        await AvailabilityRepository.LockPatientAsync(db, clinic, appointment.PatientId, ct);
        return (appointment, currentStaff, targetStaff);
    }

    private static async Task LockPractitionersAsync(
        ApplicationDbContext db,
        Guid clinic,
        Guid first,
        Guid? second,
        CancellationToken ct
    )
    {
        if (second is not Guid other || other == first)
        {
            await AvailabilityRepository.LockAsync(db, clinic, first, ct);
            return;
        }

        var (low, high) = first.CompareTo(other) < 0 ? (first, other) : (other, first);
        await AvailabilityRepository.LockAsync(db, clinic, low, ct);
        await AvailabilityRepository.LockAsync(db, clinic, high, ct);
    }

    private static async Task<(Guid OrganizationId, Guid StaffMemberId)?> ResolveStaffKeyAsync(
        ApplicationDbContext db,
        Appointment appointment,
        CancellationToken ct
    )
    {
        if (appointment.StaffOrganizationId is Guid org && appointment.StaffMemberId is Guid staff)
        {
            return (org, staff);
        }

        return await ResolvePractitionerStaffKeyAsync(
            db,
            appointment.ClinicId,
            appointment.PractitionerId,
            ct
        );
    }

    private static async Task<(Guid OrganizationId, Guid StaffMemberId)?> ResolvePractitionerStaffKeyAsync(
        ApplicationDbContext db,
        Guid clinic,
        Guid practitionerId,
        CancellationToken ct
    )
    {
        var link = await db
            .PractitionerStaffLinks.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == clinic && x.PractitionerId == practitionerId, ct);
        return link is null ? null : (link.OrganizationId, link.StaffMemberId);
    }

    private static async Task LockStaffKeysAsync(
        ApplicationDbContext db,
        (Guid OrganizationId, Guid StaffMemberId)? first,
        (Guid OrganizationId, Guid StaffMemberId)? second,
        CancellationToken ct
    )
    {
        foreach (
            var key in new[] { first, second }
                .Where(x => x.HasValue)
                .Select(x => x!.Value)
                .Distinct()
                .OrderBy(x => x.OrganizationId)
                .ThenBy(x => x.StaffMemberId)
        )
        {
            await StaffConcurrency.LockAsync(db, key.OrganizationId, key.StaffMemberId, ct);
        }
    }

    private static Task<StaffMember?> LoadStaffAsync(
        ApplicationDbContext db,
        (Guid OrganizationId, Guid StaffMemberId)? key,
        CancellationToken ct
    )
    {
        return key is { } target
            ? db
                .StaffMembers.AsNoTracking()
                .SingleOrDefaultAsync(
                    x => x.OrganizationId == target.OrganizationId && x.Id == target.StaffMemberId,
                    ct
                )
            : Task.FromResult<StaffMember?>(null);
    }

    internal static async Task<Guid> LockScheduleResourcesAsync(
        ApplicationDbContext db,
        Guid clinic,
        IQueryable<Appointment> appointments,
        AppointmentScheduleOperation operation,
        CancellationToken ct
    )
    {
        var resources =
            await appointments
                .Select(x => new
                {
                    x.PractitionerId,
                    x.ServiceId,
                    x.EquipmentId,
                })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();

        // Global lock order: practitioner -> service -> equipment -> staff -> patient.
        await AvailabilityRepository.LockAsync(db, clinic, resources.PractitionerId, ct);
        if (operation == AppointmentScheduleOperation.ProposeOrAccept)
        {
            await AvailabilityRepository.LockServiceAsync(db, clinic, resources.ServiceId, ct);
        }

        if (operation != AppointmentScheduleOperation.DeclineProposal)
        {
            await AvailabilityRepository.LockEquipmentAsync(db, clinic, resources.EquipmentId, ct);
        }

        return resources.PractitionerId;
    }
}
