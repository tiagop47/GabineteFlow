using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Dtos;

/// <summary>Choices of the RGPD/marketing consent, one per channel, never pre-selected. Both must be sent.</summary>
public sealed record SigningChoices(bool? PromotionalSms, bool? PromotionalEmail);

public sealed record SetStaffPin(string? Pin);

// Isolated tablet session.

public sealed record OpenSigningSession(Guid RequestId, string? Secret);

public sealed record SigningSessionTicket(Guid RequestId, Guid ClinicId, Guid SessionId);

/// <summary>Claims carried by the isolated cookie; every call re-reads the request.</summary>
public sealed record SigningSessionClaims(Guid RequestId, Guid ClinicId, Guid SessionId);

public sealed record SigningSessionView(
    SigningRequestStatus Status,
    string CsrfToken,
    DocumentKind Kind,
    string Title,
    string ClinicName,
    IReadOnlyList<DocumentTemplateOption> Options,
    string? RenderedText,
    string? RenderedSha256,
    int RendererVersion,
    DateTimeOffset ExpiresAtUtc,
    Guid? SignedDocumentId,
    DateTimeOffset? SignedAtUtc,
    bool HasDistinctIssuer = false
);

public sealed record SigningPreviewRequest(SigningChoices? Options);

public sealed record SigningPreview(string RenderedText, string RenderedSha256, int RendererVersion);

public sealed record SignDocumentRequest(
    SigningChoices? Options,
    string? SignerName,
    IReadOnlyList<int[][]>? Strokes,
    string? ExpectedRenderedSha256,
    int? RendererVersion
);

public sealed record SigningReceipt(Guid SignedDocumentId, string DocumentSha256, DateTimeOffset SignedAtUtc);

public sealed record SigningUnlockRequest(Guid? StaffMemberId, string? Pin, string? Actor = null);

/// <summary>
///     Who may leave the tablet on a closed request: minimal metadata for the PIN exit dialog,
///     available even after the request expired or was cancelled.
/// </summary>
public sealed record SigningSessionExitOptions(bool HasDistinctIssuer);
