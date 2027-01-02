using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Dtos;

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
