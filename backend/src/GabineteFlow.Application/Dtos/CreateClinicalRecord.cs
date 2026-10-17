using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Dtos;

public sealed record CreateClinicalRecord(
    Guid? AppointmentId,
    Guid PractitionerId,
    ClinicalRecordType Type,
    string Title,
    string Notes,
    string? Diagnosis = null,
    string? Prescription = null,
    bool IsConfidential = false,
    DateTimeOffset? RecordedAt = null
);
