using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Admin.Core.Services;

public sealed class TenantEntitlementService(
    IAdminRepository repository,
    TimeProvider clock
) : ITenantEntitlementService
{
    public async Task<TenantResolution> ResolveContextAsync(
        string userId,
        Guid? establishmentId,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(userId))
            return new TenantResolution(TenantResolutionStatus.Forbidden);

        EstablishmentAccess? targetAccess = null;

        if (establishmentId.HasValue)
        {
            var access = await repository.GetUserAccessAsync(establishmentId.Value, userId, ct);
            if (access is null || !access.Active)
                return new TenantResolution(TenantResolutionStatus.Forbidden);

            targetAccess = access;
        }
        else
        {
            var activeAccesses = await repository.ListActiveUserAccessesAsync(userId, ct);
            if (activeAccesses.Count == 0)
                return new TenantResolution(TenantResolutionStatus.Forbidden);

            var authorizedAccesses = new List<EstablishmentAccess>();
            foreach (var acc in activeAccesses)
            {
                var est = await repository.GetEstablishmentAsync(acc.EstablishmentId, ct);
                if (est is null || !est.Active || est.OrganizationId != acc.OrganizationId)
                    continue;

                var org = await repository.GetOrganizationAsync(acc.OrganizationId, ct);
                if (org is null || org.Status != OrganizationStatus.Active)
                    continue;

                authorizedAccesses.Add(acc);
            }

            if (authorizedAccesses.Count == 0)
                return new TenantResolution(TenantResolutionStatus.Forbidden);

            if (authorizedAccesses.Count > 1)
                return new TenantResolution(TenantResolutionStatus.SelectionRequired);

            targetAccess = authorizedAccesses[0];
        }

        // Verify establishment exists and is active
        var establishment = await repository.GetEstablishmentAsync(targetAccess.EstablishmentId, ct);
        if (establishment is null || !establishment.Active ||
            establishment.OrganizationId != targetAccess.OrganizationId)
            return new TenantResolution(TenantResolutionStatus.Forbidden);

        // Verify organization exists and is active
        var organization = await repository.GetOrganizationAsync(targetAccess.OrganizationId, ct);
        if (organization is null || organization.Status != OrganizationStatus.Active)
            return new TenantResolution(TenantResolutionStatus.Forbidden);

        // Verify subscription validity & operational state
        var subscription = await repository.GetSubscriptionByOrganizationAsync(targetAccess.OrganizationId, ct);
        var now = clock.GetUtcNow();
        if (subscription is null || !subscription.IsOperational(now))
            return new TenantResolution(TenantResolutionStatus.SubscriptionRestricted);

        // Load active modules
        var modules = await repository.ListModulesAsync(subscription.Id, ct);
        var activeModules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in modules.Where(m => m.Active))
        {
            if (m.Scope == ModuleScope.Organization || m.EstablishmentId == targetAccess.EstablishmentId)
            {
                activeModules.Add(m.ModuleCode);
            }
        }

        var executionContext = new TenantExecutionContext(
            targetAccess.OrganizationId,
            targetAccess.EstablishmentId,
            targetAccess.UserId,
            targetAccess.Role.ToString(),
            activeModules
        );

        return new TenantResolution(TenantResolutionStatus.Authorized, executionContext);
    }
}
