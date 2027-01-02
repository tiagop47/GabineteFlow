using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Dtos;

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
