using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;

namespace GabineteFlow.Admin.Core.Services;

public sealed class AdminReadService(IAdminRepository repository)
{
    public Task<IReadOnlyList<UserAccessView>> ListUserAccessesAsync(
        Guid organizationId,
        Guid? establishmentId,
        CancellationToken ct
    ) => repository.ListUserAccessViewsAsync(organizationId, establishmentId, ct);

    public Task<IReadOnlyList<OrganizationView>> ListOrganizationsAsync(CancellationToken ct) =>
        repository.ListOrganizationsAsync(ct);

    public Task<OrganizationView?> GetOrganizationAsync(Guid id, CancellationToken ct) =>
        repository.GetOrganizationViewAsync(id, ct);

    public Task<IReadOnlyList<EstablishmentView>> ListEstablishmentsAsync(
        Guid organizationId,
        CancellationToken ct
    ) => repository.ListEstablishmentsAsync(organizationId, ct);

    public Task<EstablishmentView?> GetEstablishmentAsync(
        Guid organizationId,
        Guid establishmentId,
        CancellationToken ct
    ) => repository.GetEstablishmentViewAsync(organizationId, establishmentId, ct);

    public Task<IReadOnlyList<CommercialAuditView>> ListAuditAsync(
        Guid? targetId,
        int limit,
        CancellationToken ct
    ) => repository.ListAuditEntriesAsync(targetId, limit, ct);
}
