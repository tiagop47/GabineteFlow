namespace GabineteFlow.Application.Dtos;

public sealed record XdSyncResult(
    int Imported,
    int TotalExisting,
    int TotalXd,
    int Linked = 0,
    int NeedsReview = 0
);

public sealed record XdMatchCandidate(
    Guid PatientId,
    string? TaxNumber,
    string? Phone,
    bool Active,
    bool Linked
);
