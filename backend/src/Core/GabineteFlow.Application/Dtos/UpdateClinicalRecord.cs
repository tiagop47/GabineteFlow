using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Dtos;

public sealed record UpdateClinicalRecord(
    ClinicalRecordType Type,
    string Title,
    string Notes,
    string? Diagnosis = null,
    string? Prescription = null,
    bool IsConfidential = false,
    int Version = 0
);
