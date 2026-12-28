using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Abstractions;

/// <summary>Documents signed on the reception tablet (slice A: RGPD/marketing consent). Team methods take the
/// resolved workspace; session methods take only the isolated cookie claims and revalidate everything.</summary>
public interface IDocumentSigningService
{
    Task<IReadOnlyList<DocumentTemplateView>> ListTemplatesAsync(
        EstablishmentExecutionContext tenant,
        DocumentKind? kind,
        CancellationToken ct
    );

    Task<DocumentTemplateView> PublishTemplateAsync(
        EstablishmentExecutionContext tenant,
        string templateKey,
        PublishDocumentTemplate request,
        CancellationToken ct
    );

    Task<SigningRequestCreated> CreateRequestAsync(
        EstablishmentExecutionContext tenant,
        CreateSigningRequest request,
        CancellationToken ct
    );

    Task<IReadOnlyList<SigningRequestView>> ListRequestsAsync(
        EstablishmentExecutionContext tenant,
        Guid patientId,
        CancellationToken ct
    );

    Task<SigningRequestView> GetRequestAsync(
        EstablishmentExecutionContext tenant,
        Guid id,
        CancellationToken ct
    );

    Task CancelRequestAsync(EstablishmentExecutionContext tenant, Guid id, CancellationToken ct);

    Task<SignedDocumentView> GetDocumentAsync(
        EstablishmentExecutionContext tenant,
        Guid id,
        CancellationToken ct
    );

    Task<SignedDocumentCopy> GetDocumentCopyAsync(
        EstablishmentExecutionContext tenant,
        Guid id,
        CancellationToken ct
    );

    /// <summary>Created is false when the same scope was already revoked (idempotent repeat).</summary>
    Task<(DocumentRevocationView Revocation, bool Created)> RevokeAsync(
        EstablishmentExecutionContext tenant,
        Guid id,
        RevokeSignedDocument request,
        CancellationToken ct
    );

    Task SetPinAsync(
        EstablishmentExecutionContext tenant,
        Guid staffMemberId,
        SetStaffPin request,
        CancellationToken ct
    );

    Task RemovePinAsync(EstablishmentExecutionContext tenant, Guid staffMemberId, CancellationToken ct);

    Task<IReadOnlyList<SignedDocumentExport>> ExportPatientAsync(
        Guid organizationId,
        IReadOnlyCollection<Guid> authorizedClinicIds,
        Guid patientId,
        CancellationToken ct
    );

    Task<SigningSessionTicket> OpenSessionAsync(OpenSigningSession request, CancellationToken ct);

    Task<SigningSessionView> GetSessionAsync(
        SigningSessionClaims session,
        string csrfToken,
        CancellationToken ct
    );

    Task<SigningPreview> PreviewAsync(
        SigningSessionClaims session,
        SigningPreviewRequest request,
        CancellationToken ct
    );

    /// <summary>Created is false for an identical replay of an already recorded submission.</summary>
    Task<(SigningReceipt Receipt, bool Created)> SignAsync(
        SigningSessionClaims session,
        SignDocumentRequest request,
        CancellationToken ct
    );

    Task<SignedDocumentCopy> GetSessionCopyAsync(SigningSessionClaims session, CancellationToken ct);

    /// <summary>Exit options for the PIN dialog; works on closed requests, unlike <see cref="GetSessionAsync"/>.</summary>
    Task<SigningSessionExitOptions> GetExitOptionsAsync(SigningSessionClaims session, CancellationToken ct);

    /// <summary>Accepts a session whose request was closed elsewhere too: only the PIN clears its cookie.</summary>
    Task UnlockAsync(SigningSessionClaims session, SigningUnlockRequest request, CancellationToken ct);

    /// <summary>Ends the signing session without a PIN so the controller can also sign out the team session.</summary>
    Task AbandonAsync(SigningSessionClaims session, CancellationToken ct);

    /// <summary>True while the cookie still names the session of an existing request; the team API stays locked
    /// on that device until the PIN exit removes the cookie.</summary>
    Task<bool> IsTabletLockedAsync(SigningSessionClaims session, CancellationToken ct);
}
