using GabineteFlow.Application.Abstractions;
using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Dtos;

/// <summary>Everything the clinic holds about one patient (GDPR art. 15/20), in a portable JSON document.</summary>
public sealed record PatientExport(
    DateTimeOffset GeneratedAt,
    PatientView Patient,
    IReadOnlyList<PatientAppointmentHistoryItem> Appointments,
    IReadOnlyList<ClinicalRecordView> ClinicalRecords,
    PatientContactPreferencesView CommunicationPreferences,
    IReadOnlyList<SaleView> Sales,
    IReadOnlyList<XdContactExport> XdContacts,
    IReadOnlyList<PatientPreIntakeExport> PreIntakes,
    IReadOnlyList<PatientSessionPackView> SessionPacks,
    IReadOnlyList<SignedDocumentExport>? SignedDocuments = null
);

/// <summary>Contact values kept to compare the record with the XD, including any conflicting XD value.</summary>
public sealed record XdContactExport(
    int XdCustomerId,
    string Field,
    string? LastSynced,
    string Issue,
    string? XdValueInConflict,
    string? PendingWrite,
    string? XdValueBeforeWrite
);

/// <summary>The operator retypes the patient's name, as with any destructive confirmation.</summary>
public sealed record AnonymizePatient(string ConfirmName, int Version);

/// <summary>One pre-intake row in the patient export, across every clinic the operator may read clinically.</summary>
public sealed record PatientPreIntakeExport(
    Guid Id,
    Guid ClinicId,
    Guid AppointmentId,
    PreIntakeStatus Status,
    string? MainReason,
    string? AllergiesOrContraindications,
    string? CurrentMedicationOrConditions,
    string? AdditionalNotes,
    DateTimeOffset? ConsentAcceptedAtUtc,
    string? ConsentVersion,
    DateTimeOffset? ConsentRevokedAtUtc,
    DateTimeOffset? SubmittedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string? PortalRequestOwnerId
);

/// <summary>
///     Backoffice read of one appointment's pre-intake: appointment access facts plus the submitted
///     clinical view (null when no Submitted pre-intake exists).
/// </summary>
public sealed record PreIntakeAppointmentSnapshot(
    Guid PatientId,
    Guid PractitionerId,
    AppointmentStatus Status,
    bool PendingApproval,
    bool ClinicalAccessAuthorized,
    ClinicalPreIntakeView? Intake
);

/// <summary>Clinical pre-intake as shown to Admin/practitioner; only ever built for Status Submitted.</summary>
public sealed record ClinicalPreIntakeView(
    Guid Id,
    Guid AppointmentId,
    Guid PatientId,
    string MainReason,
    string? AllergiesOrContraindications,
    string? CurrentMedicationOrConditions,
    string? AdditionalNotes,
    DateTimeOffset ConsentAcceptedAtUtc,
    string ConsentVersion,
    DateTimeOffset SubmittedAtUtc,
    DateTimeOffset UpdatedAtUtc
);
