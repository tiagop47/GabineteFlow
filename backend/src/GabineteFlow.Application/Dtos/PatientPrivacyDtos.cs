namespace GabineteFlow.Application.Dtos;

/// <summary>Everything the clinic holds about one patient (GDPR art. 15/20), in a portable JSON document.</summary>
public sealed record PatientExport(
    DateTimeOffset GeneratedAt,
    PatientView Patient,
    IReadOnlyList<PatientAppointmentHistoryItem> Appointments,
    IReadOnlyList<ClinicalRecordView> ClinicalRecords,
    PatientCommunicationPreferences CommunicationPreferences
);

/// <summary>The operator retypes the patient's name, as with any destructive confirmation.</summary>
public sealed record AnonymizePatient(string ConfirmName, int Version);

public sealed record PatientCommunicationPreferences(
    bool TransactionalSmsAllowed,
    bool TransactionalEmailAllowed,
    bool PromotionalSmsConsent,
    bool PromotionalEmailConsent,
    DateTimeOffset? UpdatedAt,
    string? UpdatedBy,
    int Version
);

public sealed record UpdatePatientCommunicationPreferences(
    bool TransactionalSmsAllowed,
    bool TransactionalEmailAllowed,
    bool PromotionalSmsConsent,
    bool PromotionalEmailConsent,
    int Version
);
