namespace GabineteFlow.Application.Dtos;

public sealed record CsrfTokenView(string? Token, string? UserId = null);

public sealed record TemporaryPasswordView(string TemporaryPassword);

public sealed record CreatedResourceView(Guid Id, int Version);

public sealed record ModuleLicenseView(
    string Code,
    string Name,
    IReadOnlyList<string> Dependencies,
    bool Licensed
);

public sealed record PatientOptionView(
    Guid Id,
    string Name,
    bool Active,
    string? Email = null,
    string? Phone = null,
    string? TaxNumber = null
);
