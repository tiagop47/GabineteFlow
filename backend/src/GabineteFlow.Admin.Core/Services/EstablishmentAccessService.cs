using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Admin.Core.Services;

public sealed class EstablishmentAccessService(IAdminRepository repository, TimeProvider clock)
    : IEstablishmentAccessService
{
    public async Task<EstablishmentAccessResult> ResolveContextAsync(
        string userId,
        Guid? establishmentId,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(userId))
            return new EstablishmentAccessResult(EstablishmentAccessStatus.Forbidden);

        var company = InstallationCompany.Resolve(await repository.ListOrganizationsAsync(ct));
        if (company is null || company.Status != OrganizationStatus.Active)
            return new(EstablishmentAccessStatus.Forbidden);
        var leaderEstablishments = (await repository.ListLeaderEstablishmentsAsync(userId, ct) ?? [])
            .Where(x => x.OrganizationId == company.Id && x.Active)
            .ToArray();
        var accesses = (await repository.ListActiveUserAccessesAsync(userId, ct))
            .Where(x => x.OrganizationId == company.Id && x.UserId == userId && x.Active)
            .ToList();
        foreach (var led in leaderEstablishments)
        {
            accesses.RemoveAll(x => x.EstablishmentId == led.Id);
            accesses.Add(
                new(Guid.NewGuid(), company.Id, led.Id, userId, EstablishmentRole.Admin, clock.GetUtcNow())
            );
        }
        var authorized = new List<EstablishmentAccess>();
        foreach (var access in accesses)
        {
            var establishment = await repository.GetEstablishmentAsync(access.EstablishmentId, ct);
            if (establishment is { Active: true } && establishment.OrganizationId == company.Id)
                authorized.Add(access);
        }
        if (!establishmentId.HasValue && authorized.Count > 1)
            return new(EstablishmentAccessStatus.SelectionRequired);
        var targetAccess = establishmentId.HasValue
            ? authorized.FirstOrDefault(x => x.EstablishmentId == establishmentId.Value)
            : authorized.SingleOrDefault();
        if (targetAccess is null)
            return new(EstablishmentAccessStatus.Forbidden);

        // Verify subscription validity & operational state
        var subscription = await repository.GetSubscriptionByOrganizationAsync(
            targetAccess.OrganizationId,
            ct
        );
        var now = clock.GetUtcNow();
        if (subscription is null)
            return new(EstablishmentAccessStatus.SubscriptionRestricted, Reason: "SubscriptionMissing");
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
            return new(EstablishmentAccessStatus.SubscriptionRestricted, Reason: reason);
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

        var executionContext = new EstablishmentExecutionContext(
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

        return new EstablishmentAccessResult(EstablishmentAccessStatus.Authorized, executionContext);
    }
}
