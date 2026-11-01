namespace GabineteFlow.Application.Dtos;

/// <summary>Everything the clinic holds about one patient (GDPR art. 15/20), in a portable JSON document.</summary>
public sealed record PatientExport(
    DateTimeOffset GeneratedAt,
    PatientView Patient,
    IReadOnlyList<PatientAppointmentHistoryItem> Appointments,
    IReadOnlyList<ClinicalRecordView> ClinicalRecords,
    GabineteFlow.Communications.PatientCommunicationPreferences CommunicationPreferences,
    IReadOnlyList<SaleView> Sales
);

/// <summary>The operator retypes the patient's name, as with any destructive confirmation.</summary>
public sealed record AnonymizePatient(string ConfirmName, int Version);
