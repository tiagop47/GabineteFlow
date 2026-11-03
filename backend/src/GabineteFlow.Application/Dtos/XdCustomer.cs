namespace GabineteFlow.Application.Dtos;

public sealed record XdCustomer(
    int Id,
    string Key,
    string Name,
    string? TaxNumber,
    string? Email,
    string? Phone,
    bool Inactive,
    string? SyncStamp = null
);
