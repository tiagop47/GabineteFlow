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
            staff = await StaffConcurrency.ResolveAndLockAsync(db, clinic, practitioner, ct);

        // Approval can replace the patient while we wait for the practitioner lock.
        // Anonymization takes the patient lock before writing appointment rows.
        var appointment = await appointments.SingleOrDefaultAsync(ct) ?? throw new NotFoundException();
        if (operation == AppointmentScheduleOperation.Update)
        {
            if (appointment.Version != expectedVersion)
                throw new StaleVersionException();
            staff = await StaffConcurrency.ResolveAndLockAsync(db, appointment, ct);
        }

        await AvailabilityRepository.LockPatientAsync(db, clinic, appointment.PatientId, ct);
        return (appointment, staff);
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
            await AvailabilityRepository.LockServiceAsync(db, clinic, resources.ServiceId, ct);
        if (operation != AppointmentScheduleOperation.DeclineProposal)
            await AvailabilityRepository.LockEquipmentAsync(db, clinic, resources.EquipmentId, ct);
        return resources.PractitionerId;
    }
}
