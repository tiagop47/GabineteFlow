namespace GabineteFlow.Application.Dtos;

public sealed record PatientView(
    Guid Id,
    Guid ClinicId,
    string Name,
    string? Email,
    string? Phone,
    string? TaxNumber,
    bool Active,
    DateTimeOffset CreatedAt
);
