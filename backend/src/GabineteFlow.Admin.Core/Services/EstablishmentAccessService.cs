using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Admin.Core.Services;

public sealed class EstablishmentAccessService(IAdminRepository repository, TimeProvider clock)
    : IEstablishmentAccessService
{
    private sealed record Memberships(
        Guid OrganizationId,
        IReadOnlyList<AuthorizedEstablishment> Establishments
    );

    public async Task<EstablishmentAccessResult> ResolveContextAsync(
        string userId,
        Guid? establishmentId,
        CancellationToken ct
    )
    {
        var memberships = await ReadMembershipsAsync(userId, ct);
        if (memberships is null || memberships.Establishments.Count == 0)
            return new(EstablishmentAccessStatus.Forbidden);
        if (!establishmentId.HasValue && memberships.Establishments.Count > 1)
            return new(EstablishmentAccessStatus.SelectionRequired);
        var selected = establishmentId.HasValue
            ? memberships.Establishments.SingleOrDefault(x => x.Id == establishmentId.Value)
            : memberships.Establishments.Single();
        if (selected is null)
            return new(EstablishmentAccessStatus.Forbidden);
        var (modules, reason) = await ReadOperationalModulesAsync(memberships.OrganizationId, ct);
        if (reason is not null)
            return new(EstablishmentAccessStatus.SubscriptionRestricted, Reason: reason);
        return new(
            EstablishmentAccessStatus.Authorized,
            Context(memberships.OrganizationId, userId, selected, modules)
        );
    }

    public async Task<IReadOnlyList<EstablishmentExecutionContext>> ResolveAllAsync(
        string userId,
        CancellationToken ct
    )
    {
        var memberships = await ReadMembershipsAsync(userId, ct);
        if (memberships is null || memberships.Establishments.Count == 0)
            return [];
        var (modules, reason) = await ReadOperationalModulesAsync(memberships.OrganizationId, ct);
        return reason is not null
            ? []
            : memberships
                .Establishments.Select(x => Context(memberships.OrganizationId, userId, x, modules))
                .ToArray();
    }

    private async Task<Memberships?> ReadMembershipsAsync(string userId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return null;
        var company = InstallationCompany.ResolveAuthorization(
            await repository.ListAuthorizationOrganizationsAsync(ct)
        );
        if (company is null || company.Status != OrganizationStatus.Active)
            return null;
        return new(company.Id, await repository.ListAuthorizedEstablishmentsAsync(userId, company.Id, ct));
    }

    private async Task<(IReadOnlySet<string> Modules, string? Reason)> ReadOperationalModulesAsync(
        Guid organizationId,
        CancellationToken ct
    )
    {
        var subscription = await repository.GetAuthorizationSubscriptionAsync(organizationId, ct);
        var now = clock.GetUtcNow();
        string? reason = subscription switch
        {
            null => "SubscriptionMissing",
            { Status: SubscriptionStatus.Suspended } => "SubscriptionSuspended",
            { Status: SubscriptionStatus.Cancelled } => "SubscriptionCancelled",
            _ when now < subscription.StartsAt => "SubscriptionNotStarted",
            _ when now > subscription.CurrentPeriodEnd.AddDays(subscription.GracePeriodDays) =>
                "SubscriptionExpired",
            _ when !Subscription.IsOperational(
                    subscription.Status,
                    subscription.StartsAt,
                    subscription.CurrentPeriodEnd,
                    subscription.GracePeriodDays,
                    now
                ) => "SubscriptionUnavailable",
            _ => null,
        };
        return reason is not null
            ? (new HashSet<string>(StringComparer.OrdinalIgnoreCase), reason)
            : (
                (await repository.ListAuthorizationModulesAsync(subscription!.Id, ct)).ToHashSet(
                    StringComparer.OrdinalIgnoreCase
                ),
                null
            );
    }

    private static EstablishmentExecutionContext Context(
        Guid organizationId,
        string userId,
        AuthorizedEstablishment access,
        IReadOnlySet<string> modules
    ) =>
        new(
            organizationId,
            access.Id,
            userId,
            access.Role.ToString(),
            modules,
            access.IsLeader ? "Leader" : "Member"
        );
}
