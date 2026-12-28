namespace GabineteFlow.Application.Dtos;

public sealed record CreatePatient(
    string Name,
    string? Email = null,
    string? Phone = null,
    string? TaxNumber = null,
    DateOnly? BirthDate = null
);
