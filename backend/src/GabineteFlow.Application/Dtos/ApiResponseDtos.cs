namespace GabineteFlow.Application.Dtos;

public sealed record CsrfTokenView(string? Token, string? UserId = null);

/// <summary>Only the caller's verified mailbox and the contact of their own pending request.</summary>
public sealed record PatientPortalContactView(string? Name, string? Phone, string? Email);

public sealed record PatientPortalSessionView(string? Token, PatientPortalContactView? Contact = null);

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
