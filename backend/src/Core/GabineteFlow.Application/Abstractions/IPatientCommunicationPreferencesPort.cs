namespace GabineteFlow.Application.Abstractions;

/// <summary>Application-owned representation of a patient's contact authorizations (GDPR art. 15/20).</summary>
public sealed record PatientContactPreferencesView(
    bool TransactionalSmsAllowed,
    bool TransactionalEmailAllowed,
    bool PromotionalSmsConsent,
    bool PromotionalEmailConsent,
    DateTimeOffset? UpdatedAt,
    string? UpdatedBy,
    int Version,
    bool BirthdaySmsAllowed = true
);

public sealed record UpdatePatientContactPreferencesRequest(
    bool TransactionalSmsAllowed,
    bool TransactionalEmailAllowed,
    bool PromotionalSmsConsent,
    bool PromotionalEmailConsent,
    int Version,
    bool? BirthdaySmsAllowed = null
);

/// <summary>Application-owned port over the isolated Communications module for patient preferences.</summary>
public interface IPatientContactPreferencesPort
{
    Task<PatientContactPreferencesView> GetAsync(Guid organizationId, Guid patientId, CancellationToken ct);

    Task<PatientContactPreferencesView> UpdateAsync(
        Guid clinicId,
        string actorId,
        Guid organizationId,
        Guid patientId,
        UpdatePatientContactPreferencesRequest request,
        CancellationToken ct
    );
}
