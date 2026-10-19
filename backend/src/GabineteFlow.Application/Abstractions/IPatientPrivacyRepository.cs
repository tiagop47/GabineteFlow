using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

/// <summary>Persistence for data-subject requests (GDPR) and access auditing of clinical data.</summary>
public interface IPatientPrivacyRepository
{
    Task<PatientCommunicationPreferences> GetCommunicationPreferencesAsync(Guid organizationId, Guid patientId, CancellationToken ct);
    Task<PatientCommunicationPreferences> UpdateCommunicationPreferencesAsync(ClinicContext context, Guid organizationId, Guid patientId, UpdatePatientCommunicationPreferences request, CancellationToken ct);
    Task AuditAsync(ClinicContext context, string action, Guid resource, CancellationToken ct);
    Task<bool> PractitionerTreatsPatientAsync(
        Guid clinicId,
        Guid practitionerId,
        Guid patientId,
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
