using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Domain.Entities;

namespace GabineteFlow.Admin.Core.Abstractions;

/// <summary>Segregated ISP contract for organization and establishment administration.</summary>
public interface IAdminOrganizationRepository
{
    Task<OrganizationView?> GetOrganizationViewAsync(Guid organizationId, CancellationToken ct);

    Task<EstablishmentView?> GetEstablishmentViewAsync(
        Guid organizationId,
        Guid establishmentId,
        CancellationToken ct
    );

    Task<IReadOnlyList<OrganizationView>> ListOrganizationsAsync(CancellationToken ct);
    Task<Organization?> GetOrganizationAsync(Guid id, CancellationToken ct);
    Task AddOrganizationAsync(Organization org, CancellationToken ct);
    Task UpdateOrganizationAsync(Organization org, CancellationToken ct);
    Task<IReadOnlyList<EstablishmentView>> ListEstablishmentsAsync(Guid organizationId, CancellationToken ct);
    Task<Establishment?> GetEstablishmentAsync(Guid id, CancellationToken ct);
    Task AddEstablishmentAsync(Establishment est, CancellationToken ct);
    Task UpdateEstablishmentAsync(Establishment est, CancellationToken ct);
}

/// <summary>Segregated ISP contract for commercial subscriptions and licensed modules.</summary>
public interface IAdminSubscriptionRepository
{
    Task<Subscription?> GetSubscriptionByOrganizationAsync(Guid organizationId, CancellationToken ct);
    Task<Subscription?> GetSubscriptionForUpdateAsync(Guid organizationId, CancellationToken ct);
    Task<Subscription?> GetSubscriptionAsync(Guid id, CancellationToken ct);
    Task AddSubscriptionAsync(Subscription sub, CancellationToken ct);
    Task UpdateSubscriptionAsync(Subscription sub, CancellationToken ct);
    Task<IReadOnlyList<SubscriptionModule>> ListModulesAsync(Guid subscriptionId, CancellationToken ct);
    Task AddModuleAsync(SubscriptionModule module, CancellationToken ct);
    Task UpdateModuleAsync(SubscriptionModule module, CancellationToken ct);
}

/// <summary>Segregated ISP contract for user memberships and tenant authorization queries.</summary>
public interface IAdminAuthorizationRepository
{
    Task<IReadOnlyList<UserAccessView>> ListUserAccessViewsAsync(
        Guid organizationId,
        Guid? establishmentId,
        CancellationToken ct
    );

    Task<IReadOnlyList<AuthorizationOrganization>> ListAuthorizationOrganizationsAsync(CancellationToken ct);

    Task<IReadOnlyList<AuthorizedEstablishment>> ListAuthorizedEstablishmentsAsync(
        string userId,
        Guid organizationId,
        CancellationToken ct
    );

    Task<AuthorizationSubscription?> GetAuthorizationSubscriptionAsync(
        Guid organizationId,
        CancellationToken ct
    );

    Task<IReadOnlyList<string>> ListAuthorizationModulesAsync(Guid subscriptionId, CancellationToken ct);

    Task<IReadOnlyList<Establishment>> ListLeaderEstablishmentsAsync(string userId, CancellationToken ct)
    {
        return Task.FromResult<IReadOnlyList<Establishment>>([]);
    }

    Task<IReadOnlyList<EstablishmentAccess>> ListUserAccessesByOrganizationAsync(
        Guid organizationId,
        CancellationToken ct
    );

    Task<IReadOnlyList<EstablishmentAccess>> ListUserAccessesByEstablishmentAsync(
        Guid establishmentId,
        CancellationToken ct
    );

    Task<IReadOnlyList<EstablishmentAccess>> ListActiveUserAccessesAsync(string userId, CancellationToken ct);
    Task<EstablishmentAccess?> GetUserAccessAsync(Guid establishmentId, string userId, CancellationToken ct);
    Task<int> CountDistinctActiveUsersInOrganizationAsync(Guid organizationId, CancellationToken ct);
    Task AddUserAccessAsync(EstablishmentAccess access, CancellationToken ct);
    Task UpdateUserAccessAsync(EstablishmentAccess access, CancellationToken ct);
}

/// <summary>Segregated ISP contract for commercial audit trail persistence.</summary>
public interface IAdminAuditRepository
{
    Task AddAuditEntryAsync(CommercialAuditEntry audit, CancellationToken ct);

    Task<IReadOnlyList<CommercialAuditView>> ListAuditEntriesAsync(
        Guid? targetId,
        int limit,
        CancellationToken ct
    );
}

/// <summary>Segregated ISP contract for external integration connections and SMS reconciliation.</summary>
public interface IAdminIntegrationRepository
{
    Task<IReadOnlyList<IntegrationConnection>> ListIntegrationsByOrganizationAsync(
        Guid organizationId,
        CancellationToken ct
    );

    Task<IntegrationConnection?> GetIntegrationAsync(Guid id, CancellationToken ct);
    Task<bool> HasUnresolvedSmsSubmissionsAsync(Guid organizationId, CancellationToken ct);
    Task<IReadOnlyList<Guid>> ListOpenUnknownSmsAsync(Guid organizationId, CancellationToken ct);

    Task<IReadOnlyList<Guid>> CloseUnknownSmsWithoutResendAsync(
        Guid organizationId,
        DateTimeOffset closedAt,
        Guid[] reviewedIds,
        CancellationToken ct
    );

    Task<IntegrationConnection?> GetIntegrationByEstablishmentAsync(
        Guid establishmentId,
        CancellationToken ct
    );

    Task AddIntegrationConnectionAsync(IntegrationConnection connection, CancellationToken ct);
    Task UpdateIntegrationConnectionAsync(IntegrationConnection connection, CancellationToken ct);
    Task DeleteIntegrationConnectionAsync(Guid id, CancellationToken ct);

    Task<IReadOnlyList<IntegrationEstablishmentView>> ListIntegrationEstablishmentsAsync(
        IReadOnlyCollection<Guid> integrationIds,
        CancellationToken ct
    );

    Task<IReadOnlyList<EstablishmentOwnerView>> ListEstablishmentOwnersAsync(
        IReadOnlyCollection<Guid> establishmentIds,
        CancellationToken ct
    );

    Task<IReadOnlyList<Guid>> ListEstablishmentIdsForIntegrationAsync(
        Guid integrationId,
        CancellationToken ct
    );

    Task SetEstablishmentIntegrationsAsync(
        Guid integrationId,
        IEnumerable<Guid> establishmentIds,
        CancellationToken ct
    );
}

/// <summary>Segregated ISP contract for atomic transactional boundaries in the Admin control plane.</summary>
public interface IAdminTransactionRunner
{
    Task<T> ExecuteInTransactionAsync<T>(Func<Task<T>> operation, CancellationToken ct);
    Task ExecuteInTransactionAsync(Func<Task> operation, CancellationToken ct);
}

/// <summary>Segregated ISP contract for PostgreSQL operational metrics and platform telemetry.</summary>
public interface IAdminTelemetryRepository
{
    Task<(long DatabaseSizeBytes, int ActiveConnections)> GetPostgresOperationalMetricsAsync(
        CancellationToken ct
    );

    Task<IReadOnlyList<DailyMetricPointView>> GetRealDailyTelemetryPointsAsync(
        Guid? organizationId,
        int days,
        CancellationToken ct
    );

    Task<IReadOnlyDictionary<Guid, OrganizationActivityView>> GetOrganizationActivityAsync(
        DateTimeOffset now,
        CancellationToken ct
    );
}
