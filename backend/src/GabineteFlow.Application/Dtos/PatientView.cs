namespace GabineteFlow.Application.Dtos;

public sealed record PatientView(
    Guid Id,
    Guid OrganizationId,
    string Name,
    string? Email,
    string? Phone,
    string? TaxNumber,
    bool Active,
    DateTimeOffset CreatedAt,
    int Version = 1,
    bool IsAnonymized = false,
    DateOnly? BirthDate = null,
    bool BirthDateReadOnly = false,
    DateOnly? LocalBirthDate = null,
    bool IsArchived = false
);
