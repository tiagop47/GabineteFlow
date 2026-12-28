using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Infrastructure.Services;

/// <summary>
/// Compatibility facade composing the four segregated document-signing services.
/// New consumers should inject <see cref="IDocumentTemplateService"/>, <see cref="ISigningRequestService"/>,
/// <see cref="IStaffPinService"/> or <see cref="ISigningSessionService"/> directly (ISP).
/// </summary>
public sealed class DocumentSigningService(
    IDocumentTemplateService templates,
    ISigningRequestService requests,
    IStaffPinService pins,
    ISigningSessionService sessions
) : IDocumentSigningService
{
    public static readonly TimeSpan RequestLifetime = DocumentSigningSupport.RequestLifetime;

    public Task<IReadOnlyList<DocumentTemplateView>> ListTemplatesAsync(
        EstablishmentExecutionContext tenant,
        DocumentKind? kind,
        CancellationToken ct
    ) => templates.ListTemplatesAsync(tenant, kind, ct);

    public Task<DocumentTemplateView> PublishTemplateAsync(
        EstablishmentExecutionContext tenant,
        string templateKey,
        PublishDocumentTemplate request,
        CancellationToken ct
    ) => templates.PublishTemplateAsync(tenant, templateKey, request, ct);

    public Task<SigningRequestCreated> CreateRequestAsync(
        EstablishmentExecutionContext tenant,
        CreateSigningRequest request,
        CancellationToken ct
    ) => requests.CreateRequestAsync(tenant, request, ct);

    public Task<IReadOnlyList<SigningRequestView>> ListRequestsAsync(
        EstablishmentExecutionContext tenant,
        Guid patientId,
        CancellationToken ct
    ) => requests.ListRequestsAsync(tenant, patientId, ct);

    public Task<SigningRequestView> GetRequestAsync(
        EstablishmentExecutionContext tenant,
        Guid id,
        CancellationToken ct
    ) => requests.GetRequestAsync(tenant, id, ct);

    public Task CancelRequestAsync(EstablishmentExecutionContext tenant, Guid id, CancellationToken ct) =>
        requests.CancelRequestAsync(tenant, id, ct);

    public Task<SignedDocumentView> GetDocumentAsync(
        EstablishmentExecutionContext tenant,
        Guid id,
        CancellationToken ct
    ) => requests.GetDocumentAsync(tenant, id, ct);

    public Task<SignedDocumentCopy> GetDocumentCopyAsync(
        EstablishmentExecutionContext tenant,
        Guid id,
        CancellationToken ct
    ) => requests.GetDocumentCopyAsync(tenant, id, ct);

    public Task<(DocumentRevocationView Revocation, bool Created)> RevokeAsync(
        EstablishmentExecutionContext tenant,
        Guid id,
        RevokeSignedDocument request,
        CancellationToken ct
    ) => requests.RevokeAsync(tenant, id, request, ct);

    public Task<IReadOnlyList<SignedDocumentExport>> ExportPatientAsync(
        Guid organizationId,
        IReadOnlyCollection<Guid> authorizedClinicIds,
        Guid patientId,
        CancellationToken ct
    ) => requests.ExportPatientAsync(organizationId, authorizedClinicIds, patientId, ct);

    public Task SetPinAsync(
        EstablishmentExecutionContext tenant,
        Guid staffMemberId,
        SetStaffPin request,
        CancellationToken ct
    ) => pins.SetPinAsync(tenant, staffMemberId, request, ct);

    public Task RemovePinAsync(
        EstablishmentExecutionContext tenant,
        Guid staffMemberId,
        CancellationToken ct
    ) => pins.RemovePinAsync(tenant, staffMemberId, ct);

    public Task<SigningSessionTicket> OpenSessionAsync(OpenSigningSession request, CancellationToken ct) =>
        sessions.OpenSessionAsync(request, ct);

    public Task<SigningSessionView> GetSessionAsync(
        SigningSessionClaims session,
        string csrfToken,
        CancellationToken ct
    ) => sessions.GetSessionAsync(session, csrfToken, ct);

    public Task<SigningPreview> PreviewAsync(
        SigningSessionClaims session,
        SigningPreviewRequest request,
        CancellationToken ct
    ) => sessions.PreviewAsync(session, request, ct);

    public Task<(SigningReceipt Receipt, bool Created)> SignAsync(
        SigningSessionClaims session,
        SignDocumentRequest request,
        CancellationToken ct
    ) => sessions.SignAsync(session, request, ct);

    public Task<SignedDocumentCopy> GetSessionCopyAsync(SigningSessionClaims session, CancellationToken ct) =>
        sessions.GetSessionCopyAsync(session, ct);

    public Task<SigningSessionExitOptions> GetExitOptionsAsync(
        SigningSessionClaims session,
        CancellationToken ct
    ) => sessions.GetExitOptionsAsync(session, ct);

    public Task UnlockAsync(
        SigningSessionClaims session,
        SigningUnlockRequest request,
        CancellationToken ct
    ) => sessions.UnlockAsync(session, request, ct);

    public Task AbandonAsync(SigningSessionClaims session, CancellationToken ct) =>
        sessions.AbandonAsync(session, ct);

    public Task<bool> IsTabletLockedAsync(SigningSessionClaims session, CancellationToken ct) =>
        sessions.IsTabletLockedAsync(session, ct);
}
