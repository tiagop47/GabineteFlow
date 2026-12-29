using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Application.Services;

public sealed class OnlineBookingPortalRequestsService(
    IOnlineBookingPortalRepository portal,
    TimeProvider clock
)
{
    public Task<PortalBookingRequests> ListPortalRequestsAsync(
        PublicBookingTarget target,
        string ownerId,
        int page,
        CancellationToken ct
    ) => portal.ListPortalRequestsAsync(target, ownerId, page, clock.GetUtcNow(), ct);

    public Task<PortalPreIntakeView?> GetPortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        CancellationToken ct
    ) => portal.GetPortalPreIntakeAsync(target, ownerId, appointmentId, clock.GetUtcNow(), ct);

    public Task<PortalPreIntakeView> SavePortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        SavePortalPreIntakeRequest request,
        CancellationToken ct
    ) => portal.SavePortalPreIntakeAsync(target, ownerId, appointmentId, request, clock.GetUtcNow(), ct);

    public Task<PortalPreIntakeView> RevokePortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int? version,
        CancellationToken ct
    ) => portal.RevokePortalPreIntakeAsync(target, ownerId, appointmentId, version, clock.GetUtcNow(), ct);

    public Task<PortalBookingRequest> AcceptProposalAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int proposalVersion,
        Func<CancellationToken, Task<bool>> isLicensed,
        CancellationToken ct
    )
    {
        Rules.Identifier(appointmentId, "Marcação");
        if (proposalVersion < 1)
            throw new DomainException("Versão de proposta inválida.");
        return portal.AcceptProposalAsync(
            target,
            ownerId,
            appointmentId,
            proposalVersion,
            clock.GetUtcNow(),
            isLicensed,
            ct
        );
    }

    public Task<PortalBookingRequest> DeclineProposalAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int proposalVersion,
        Func<CancellationToken, Task<bool>> isLicensed,
        CancellationToken ct
    )
    {
        Rules.Identifier(appointmentId, "Marcação");
        if (proposalVersion < 1)
            throw new DomainException("Versão de proposta inválida.");
        return portal.DeclineProposalAsync(
            target,
            ownerId,
            appointmentId,
            proposalVersion,
            clock.GetUtcNow(),
            isLicensed,
            ct
        );
    }
}
