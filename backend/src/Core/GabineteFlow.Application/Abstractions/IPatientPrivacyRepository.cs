using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

/// <summary>Persistence for data-subject requests (GDPR) and access auditing of clinical data.</summary>
public interface IPatientPrivacyRepository
{
    Task AuditAsync(ClinicContext context, string action, Guid resource, CancellationToken ct);

    Task<bool> PractitionerTreatsPatientAsync(
        Guid clinicId,
        Guid practitionerId,
        Guid patientId,
        CancellationToken ct
    );

    Task<IReadOnlyList<XdContactExport>> XdContactsAsync(
        IReadOnlyCollection<Guid> clinicIds,
        Guid patientId,
        CancellationToken ct
    );

    /// <summary>Appointment access facts plus the submitted pre-intake (if any) for the clinical read endpoint.</summary>
    Task<PreIntakeAppointmentSnapshot?> GetPreIntakeSnapshotAsync(
        Guid clinicId,
        Guid appointmentId,
        CancellationToken ct
    );

    Task<bool> HasUpcomingAppointmentsAsync(
        Guid organizationId,
        Guid patientId,
        DateTimeOffset now,
        CancellationToken ct
    );

    /// <summary>Removes identifying data of one patient (optimistic version), audited in the same transaction.</summary>
    Task<int> AnonymizeAsync(
        ClinicContext context,
        Guid organizationId,
        Guid patientId,
        int version,
        CancellationToken ct
    );
}
