using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Admin.Core.Services;

public sealed class TenantEntitlementService(IAdminRepository repository, TimeProvider clock)
    : ITenantEntitlementService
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
        var leaderEstablishments = await repository.ListLeaderEstablishmentsAsync(userId, ct) ?? [];

        if (establishmentId.HasValue)
        {
            var access = await repository.GetUserAccessAsync(establishmentId.Value, userId, ct);
            var ledEstablishment = leaderEstablishments.FirstOrDefault(x => x.Id == establishmentId.Value);
            if (ledEstablishment is not null)
                access = new(
                    Guid.NewGuid(),
                    ledEstablishment.OrganizationId,
                    ledEstablishment.Id,
                    userId,
                    EstablishmentRole.Admin,
                    clock.GetUtcNow()
                );
            if (
                access is null
                || !access.Active
                || access.UserId != userId
                || access.EstablishmentId != establishmentId.Value
            )
                return new TenantResolution(TenantResolutionStatus.Forbidden);

            targetAccess = access;
        }
        else
        {
            var activeAccesses = (await repository.ListActiveUserAccessesAsync(userId, ct)).ToList();
            foreach (var led in leaderEstablishments)
            {
                activeAccesses.RemoveAll(x => x.EstablishmentId == led.Id);
                activeAccesses.Add(
                    new(
                        Guid.NewGuid(),
                        led.OrganizationId,
                        led.Id,
                        userId,
                        EstablishmentRole.Admin,
                        clock.GetUtcNow()
                    )
                );
            }
            if (activeAccesses.Count == 0)
                return new TenantResolution(TenantResolutionStatus.Forbidden);

            var authorizedAccesses = new List<EstablishmentAccess>();
            foreach (var acc in activeAccesses)
            {
                if (!acc.Active || acc.UserId != userId)
                    continue;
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
        if (
            establishment is null
            || !establishment.Active
            || establishment.OrganizationId != targetAccess.OrganizationId
        )
            return new TenantResolution(TenantResolutionStatus.Forbidden);

        // Verify organization exists and is active
        var organization = await repository.GetOrganizationAsync(targetAccess.OrganizationId, ct);
        if (organization is null || organization.Status != OrganizationStatus.Active)
            return new TenantResolution(TenantResolutionStatus.Forbidden);

        // Verify subscription validity & operational state
        var subscription = await repository.GetSubscriptionByOrganizationAsync(
            targetAccess.OrganizationId,
            ct
        );
        var now = clock.GetUtcNow();
        if (subscription is null)
            return new(TenantResolutionStatus.SubscriptionRestricted, Reason: "SubscriptionMissing");
        if (!subscription.IsOperational(now))
        {
            var reason = subscription.Status switch
            {
                SubscriptionStatus.Suspended => "SubscriptionSuspended",
                SubscriptionStatus.Cancelled => "SubscriptionCancelled",
                _ when now < subscription.StartsAt => "SubscriptionNotStarted",
                _ when now > subscription.CurrentPeriodEnd.AddDays(subscription.GracePeriodDays) =>
                    "SubscriptionExpired",
                _ => "SubscriptionUnavailable",
            };
            return new(TenantResolutionStatus.SubscriptionRestricted, Reason: reason);
        }

        // Load active modules
        var modules = await repository.ListModulesAsync(subscription.Id, ct);
        var activeModules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in modules.Where(m => m.Active))
        {
            if (m.Scope == ModuleScope.Organization && m.EstablishmentId is null)
            {
                activeModules.Add(m.ModuleCode);
            }
        }

        var executionContext = new TenantExecutionContext(
            targetAccess.OrganizationId,
            targetAccess.EstablishmentId,
            targetAccess.UserId,
            targetAccess.Role.ToString(),
            activeModules,
            leaderEstablishments.Any(x =>
                x.Id == targetAccess.EstablishmentId && x.OrganizationId == targetAccess.OrganizationId
            )
                ? "Leader"
                : "Member"
        );

        return new TenantResolution(TenantResolutionStatus.Authorized, executionContext);
    }
}
