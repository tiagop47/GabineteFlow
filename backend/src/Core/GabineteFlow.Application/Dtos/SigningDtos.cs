using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Dtos;

/// <summary>Choices of the RGPD/marketing consent, one per channel, never pre-selected. Both must be sent.</summary>
public sealed record SigningChoices(bool? PromotionalSms, bool? PromotionalEmail);

public sealed record DocumentTemplateOption(string Key, string Label);

public sealed record DocumentTemplateView(
    Guid Id,
    string TemplateKey,
    DocumentKind Kind,
    int Revision,
    string Title,
    string BodyText,
    IReadOnlyList<DocumentTemplateOption> Options,
    DocumentTemplateStatus Status,
    DateTimeOffset PublishedAtUtc
);

public sealed record PublishDocumentTemplate(
    string? Title,
    string? BodyText,
    IReadOnlyList<DocumentTemplateOption>? Options
);

public sealed record CreateSigningRequest(
    Guid PatientId,
    Guid? TemplateVersionId,
    Guid? WitnessStaffMemberId
);

/// <summary>Returned once: the secret is never stored in clear and never goes in a URL.</summary>
public sealed record SigningRequestCreated(Guid RequestId, string AccessSecret, DateTimeOffset ExpiresAtUtc);

/// <summary>Status of a request for the patient record: no text, strokes or signer name.</summary>
public sealed record SigningRequestView(
    Guid Id,
    Guid PatientId,
    DocumentKind Kind,
    SigningRequestStatus Status,
    string? StatusReason,
    int TemplateRevision,
    string Title,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    Guid WitnessStaffMemberId,
    Guid? SignedDocumentId,
    DateTimeOffset? ClosedAtUtc
);

public sealed record DocumentRevocationView(
    Guid Id,
    Guid SignedDocumentId,
    DocumentRevocationScope Scope,
    DateTimeOffset RevokedAtUtc,
    string RevokedByUserId
);

/// <summary>Proof metadata for the leader, with the effective consent after revocations.</summary>
public sealed record SignedDocumentView(
    Guid Id,
    Guid ClinicId,
    Guid PatientId,
    Guid SigningRequestId,
    DocumentKind Kind,
    string Title,
    int TemplateRevision,
    string DocumentSha256,
    string SignerName,
    SigningChoices Options,
    DateTimeOffset SignedAtUtc,
    Guid WitnessStaffMemberId,
    IReadOnlyList<DocumentRevocationView> Revocations,
    bool EffectivePromotionalSms,
    bool EffectivePromotionalEmail
);

/// <summary>
///     Exact copy, format v1: canonical text, options, signer, strokes and the SHA-256 of the UTF-8 bytes of
///     <see cref="DocumentText" />.
/// </summary>
public sealed record SignedDocumentCopy(
    int FormatVersion,
    Guid SignedDocumentId,
    Guid SigningRequestId,
    DocumentKind Kind,
    string TemplateKey,
    int TemplateRevision,
    int RendererVersion,
    string Title,
    string DocumentText,
    string DocumentSha256,
    SigningChoices Options,
    string SignerName,
    int StrokeFormatVersion,
    IReadOnlyList<int[][]> Strokes,
    DateTimeOffset SignedAtUtc,
    Guid WitnessStaffMemberId,
    Guid ClinicId,
    string ClinicName
);

/// <summary>RGPD export: every proof of the patient in the organization with its revocation events.</summary>
public sealed record SignedDocumentExport(
    SignedDocumentCopy Copy,
    IReadOnlyList<DocumentRevocationView> Revocations
);

public sealed record RevokeSignedDocument(DocumentRevocationScope? Scope);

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
