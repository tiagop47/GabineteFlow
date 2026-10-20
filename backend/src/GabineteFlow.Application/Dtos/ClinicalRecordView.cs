using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Dtos;

public sealed record ClinicalRecordView(
    Guid Id,
    Guid PatientId,
    Guid? AppointmentId,
    Guid PractitionerId,
    string PractitionerName,
    ClinicalRecordType Type,
    string Title,
    string Notes,
    string? Diagnosis,
    string? Prescription,
    bool IsConfidential,
    DateTimeOffset RecordedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    int Version = 1
);
