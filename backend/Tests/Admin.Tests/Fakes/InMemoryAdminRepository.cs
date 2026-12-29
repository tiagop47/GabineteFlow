using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;

namespace GabineteFlow.Admin.Tests.Fakes;

public sealed class InMemoryAdminRepository : IAdminRepository
{
    public Task<IReadOnlyList<UserAccessView>> ListUserAccessViewsAsync(
        Guid organizationId,
        Guid? establishmentId,
        CancellationToken ct
    )
    {
        return Task.FromResult<IReadOnlyList<UserAccessView>>(
            EstablishmentAccesses
                .Where(x =>
                    x.OrganizationId == organizationId
                    && (!establishmentId.HasValue || x.EstablishmentId == establishmentId.Value)
                )
                .Select(x => new UserAccessView(
                    x.Id,
                    x.OrganizationId,
                    x.EstablishmentId,
                    x.UserId,
                    x.Role,
                    x.Active,
                    x.GrantedAt
                ))
                .ToArray()
        );
    }

    public Task<OrganizationView?> GetOrganizationViewAsync(Guid organizationId, CancellationToken ct)
    {
        return Task.FromResult(
            Organizations
                .Where(x => x.Id == organizationId)
                .Select(x => new OrganizationView(
                    x.Id,
                    x.LegalName,
                    x.TradeName,
                    x.VatNumber,
                    x.Status,
                    x.CreatedAt
                ))
                .SingleOrDefault()
        );
    }

    public Task<EstablishmentView?> GetEstablishmentViewAsync(
        Guid organizationId,
        Guid establishmentId,
        CancellationToken ct
    )
    {
        return Task.FromResult(
            Establishments
                .Where(x => x.OrganizationId == organizationId && x.Id == establishmentId)
                .Select(x => new EstablishmentView(
                    x.Id,
                    x.OrganizationId,
                    x.Name,
                    x.TimeZone,
                    x.Active,
                    x.CreatedAt
                ))
                .SingleOrDefault()
        );
    }

    public Task<IReadOnlyList<AuthorizationOrganization>> ListAuthorizationOrganizationsAsync(
        CancellationToken ct
    )
    {
        return Task.FromResult<IReadOnlyList<AuthorizationOrganization>>(
            Organizations
                .OrderBy(x => x.Id)
                .Take(2)
                .Select(x => new AuthorizationOrganization(x.Id, x.Status))
                .ToArray()
        );
    }

    public Task<IReadOnlyList<AuthorizedEstablishment>> ListAuthorizedEstablishmentsAsync(
        string userId,
        Guid organizationId,
        CancellationToken ct
    )
    {
        return Task.FromResult<IReadOnlyList<AuthorizedEstablishment>>(
            (
                from access in EstablishmentAccesses
                join establishment in Establishments on access.EstablishmentId equals establishment.Id
                where
                    access.UserId == userId
                    && access.Active
                    && access.OrganizationId == organizationId
                    && establishment.Active
                    && establishment.OrganizationId == organizationId
                select new AuthorizedEstablishment(establishment.Id, access.Role, false)
            ).ToArray()
        );
    }

    public Task<AuthorizationSubscription?> GetAuthorizationSubscriptionAsync(
        Guid organizationId,
        CancellationToken ct
    )
    {
        var x = Subscriptions.SingleOrDefault(x => x.OrganizationId == organizationId);
        return Task.FromResult(
            x is null
                ? null
                : new AuthorizationSubscription(
                    x.Id,
                    x.Status,
                    x.StartsAt,
                    x.CurrentPeriodEnd,
                    x.GracePeriodDays
                )
        );
    }

    public Task<IReadOnlyList<string>> ListAuthorizationModulesAsync(
        Guid subscriptionId,
        CancellationToken ct
    )
    {
        return Task.FromResult<IReadOnlyList<string>>(
            SubscriptionModules
                .Where(x =>
                    x.SubscriptionId == subscriptionId
                    && x.Active
                    && x.Scope == ModuleScope.Organization
                    && x.EstablishmentId is null
                )
                .Select(x => x.ModuleCode)
                .ToArray()
        );
    }

    public List<Organization> Organizations { get; } = [];
    public List<Establishment> Establishments { get; } = [];
    public List<OperationalClinic> OperationalClinics { get; } = [];
    public List<Subscription> Subscriptions { get; } = [];
    public List<SubscriptionModule> SubscriptionModules { get; } = [];
    public List<EstablishmentAccess> EstablishmentAccesses { get; } = [];
    public List<CommercialAuditEntry> CommercialAuditEntries { get; } = [];
    public List<IntegrationConnection> IntegrationConnections { get; } = [];
    public List<EstablishmentIntegration> EstablishmentIntegrations { get; } = [];

    // Organizations
    public Task<IReadOnlyList<OrganizationView>> ListOrganizationsAsync(CancellationToken ct)
    {
        var list = Organizations
            .OrderBy(o => o.LegalName)
            .Select(o => new OrganizationView(
                o.Id,
                o.LegalName,
                o.TradeName,
                o.VatNumber,
                o.Status,
                o.CreatedAt
            ))
            .ToList();
        // Mirrors AdminRepository: a missing or ambiguous installation company is refused, not listed.
        InstallationCompany.Resolve(list);
        return Task.FromResult<IReadOnlyList<OrganizationView>>(list);
    }

    public Task<Organization?> GetOrganizationAsync(Guid id, CancellationToken ct)
    {
        return Task.FromResult(Organizations.FirstOrDefault(o => o.Id == id));
    }

    public Task AddOrganizationAsync(Organization org, CancellationToken ct)
    {
        Organizations.Add(org);
        return Task.CompletedTask;
    }

    public Task UpdateOrganizationAsync(Organization org, CancellationToken ct)
    {
        var idx = Organizations.FindIndex(o => o.Id == org.Id);
        if (idx >= 0)
        {
            Organizations[idx] = org;
        }

        return Task.CompletedTask;
    }

    // Establishments
    public Task<IReadOnlyList<EstablishmentView>> ListEstablishmentsAsync(
        Guid organizationId,
        CancellationToken ct
    )
    {
        var list = Establishments
            .Where(e => e.OrganizationId == organizationId)
            .OrderBy(e => e.Name)
            .Select(e => new EstablishmentView(
                e.Id,
                e.OrganizationId,
                e.Name,
                e.TimeZone,
                e.Active,
                e.CreatedAt
            ))
            .ToList();
        return Task.FromResult<IReadOnlyList<EstablishmentView>>(list);
    }

    public Task<Establishment?> GetEstablishmentAsync(Guid id, CancellationToken ct)
    {
        return Task.FromResult(Establishments.FirstOrDefault(e => e.Id == id));
    }

    public Task AddEstablishmentAsync(Establishment est, CancellationToken ct)
    {
        Establishments.Add(est);
        if (!OperationalClinics.Any(c => c.Id == est.Id))
        {
            OperationalClinics.Add(new OperationalClinic(est.Id, est.Name, est.TimeZone));
        }

        return Task.CompletedTask;
    }

    public Task UpdateEstablishmentAsync(Establishment est, CancellationToken ct)
    {
        var idx = Establishments.FindIndex(e => e.Id == est.Id);
        if (idx >= 0)
        {
            Establishments[idx] = est;
        }

        var clinic = OperationalClinics.FirstOrDefault(c => c.Id == est.Id);
        if (clinic is not null)
        {
            clinic.Name = est.Name;
            clinic.TimeZone = est.TimeZone;
        }

        return Task.CompletedTask;
    }

    // Subscriptions
    public Task<Subscription?> GetSubscriptionByOrganizationAsync(Guid organizationId, CancellationToken ct)
    {
        return Task.FromResult(Subscriptions.FirstOrDefault(s => s.OrganizationId == organizationId));
    }

    public Task<Subscription?> GetSubscriptionForUpdateAsync(Guid organizationId, CancellationToken ct)
    {
        return GetSubscriptionByOrganizationAsync(organizationId, ct);
    }

    public Task<Subscription?> GetSubscriptionAsync(Guid id, CancellationToken ct)
    {
        return Task.FromResult(Subscriptions.FirstOrDefault(s => s.Id == id));
    }

    public Task AddSubscriptionAsync(Subscription sub, CancellationToken ct)
    {
        Subscriptions.Add(sub);
        return Task.CompletedTask;
    }

    public Task UpdateSubscriptionAsync(Subscription sub, CancellationToken ct)
    {
        var idx = Subscriptions.FindIndex(s => s.Id == sub.Id);
        if (idx >= 0)
        {
            Subscriptions[idx] = sub;
        }

        return Task.CompletedTask;
    }

    // Modules
    public Task<IReadOnlyList<SubscriptionModule>> ListModulesAsync(Guid subscriptionId, CancellationToken ct)
    {
        var list = SubscriptionModules.Where(m => m.SubscriptionId == subscriptionId).ToList();
        return Task.FromResult<IReadOnlyList<SubscriptionModule>>(list);
    }

    public Task AddModuleAsync(SubscriptionModule module, CancellationToken ct)
    {
        SubscriptionModules.Add(module);
        return Task.CompletedTask;
    }

    public Task UpdateModuleAsync(SubscriptionModule module, CancellationToken ct)
    {
        var idx = SubscriptionModules.FindIndex(m => m.Id == module.Id);
        if (idx >= 0)
        {
            SubscriptionModules[idx] = module;
        }

        return Task.CompletedTask;
    }

    // User Access
    public Task<IReadOnlyList<EstablishmentAccess>> ListUserAccessesByOrganizationAsync(
        Guid organizationId,
        CancellationToken ct
    )
    {
        var list = EstablishmentAccesses.Where(a => a.OrganizationId == organizationId).ToList();
        return Task.FromResult<IReadOnlyList<EstablishmentAccess>>(list);
    }

    public Task<IReadOnlyList<EstablishmentAccess>> ListUserAccessesByEstablishmentAsync(
        Guid establishmentId,
        CancellationToken ct
    )
    {
        var list = EstablishmentAccesses.Where(a => a.EstablishmentId == establishmentId).ToList();
        return Task.FromResult<IReadOnlyList<EstablishmentAccess>>(list);
    }

    public Task<IReadOnlyList<EstablishmentAccess>> ListActiveUserAccessesAsync(
        string userId,
        CancellationToken ct
    )
    {
        var list = EstablishmentAccesses.Where(a => a.UserId == userId && a.Active).ToList();
        return Task.FromResult<IReadOnlyList<EstablishmentAccess>>(list);
    }

    public Task<EstablishmentAccess?> GetUserAccessAsync(
        Guid establishmentId,
        string userId,
        CancellationToken ct
    )
    {
        return Task.FromResult(
            EstablishmentAccesses.FirstOrDefault(a =>
                a.EstablishmentId == establishmentId && a.UserId == userId
            )
        );
    }

    public Task<int> CountDistinctActiveUsersInOrganizationAsync(Guid organizationId, CancellationToken ct)
    {
        var count = EstablishmentAccesses
            .Where(a => a.OrganizationId == organizationId && a.Active)
            .Select(a => a.UserId)
            .Distinct()
            .Count();
        return Task.FromResult(count);
    }

    public Task AddUserAccessAsync(EstablishmentAccess access, CancellationToken ct)
    {
        EstablishmentAccesses.Add(access);
        return Task.CompletedTask;
    }

    public Task UpdateUserAccessAsync(EstablishmentAccess access, CancellationToken ct)
    {
        var idx = EstablishmentAccesses.FindIndex(a => a.Id == access.Id);
        if (idx >= 0)
        {
            EstablishmentAccesses[idx] = access;
        }

        return Task.CompletedTask;
    }

    // Audits
    public Task AddAuditEntryAsync(CommercialAuditEntry audit, CancellationToken ct)
    {
        CommercialAuditEntries.Add(audit);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<CommercialAuditView>> ListAuditEntriesAsync(
        Guid? targetId,
        int limit,
        CancellationToken ct
    )
    {
        var query = CommercialAuditEntries.AsEnumerable();
        if (targetId.HasValue)
        {
            query = query.Where(a => a.TargetId == targetId.Value);
        }

        var list = query
            .OrderByDescending(a => a.CreatedAt)
            .Take(limit <= 0 ? 50 : Math.Min(limit, 200))
            .Select(a => new CommercialAuditView(
                a.Id,
                a.ActorId,
                a.Action,
                a.TargetType,
                a.TargetId,
                a.Details,
                a.CreatedAt
            ))
            .ToList();
        return Task.FromResult<IReadOnlyList<CommercialAuditView>>(list);
    }

    // Integrations
    public Task<IReadOnlyList<IntegrationConnection>> ListIntegrationsByOrganizationAsync(
        Guid organizationId,
        CancellationToken ct
    )
    {
        var list = IntegrationConnections
            .Where(i => i.OrganizationId == organizationId)
            .OrderBy(i => i.Name)
            .ToList();
        return Task.FromResult<IReadOnlyList<IntegrationConnection>>(list);
    }

    public HashSet<Guid> OrganizationsWithUnresolvedSms { get; } = [];
    public Dictionary<Guid, List<Guid>> OpenUnknownSms { get; } = [];

    public Task<IReadOnlyList<Guid>> ListOpenUnknownSmsAsync(Guid organizationId, CancellationToken ct)
    {
        return Task.FromResult<IReadOnlyList<Guid>>(OpenUnknownSms.GetValueOrDefault(organizationId) ?? []);
    }

    public Task<IReadOnlyList<Guid>> CloseUnknownSmsWithoutResendAsync(
        Guid organizationId,
        DateTimeOffset closedAt,
        Guid[] reviewedIds,
        CancellationToken ct
    )
    {
        var closed = OpenUnknownSms.Remove(organizationId, out var ids) ? ids : [];
        if (closed.Count > 0)
        {
            OrganizationsWithUnresolvedSms.Remove(organizationId);
        }

        return Task.FromResult<IReadOnlyList<Guid>>(closed);
    }

    public Task<bool> HasUnresolvedSmsSubmissionsAsync(Guid organizationId, CancellationToken ct)
    {
        return Task.FromResult(OrganizationsWithUnresolvedSms.Contains(organizationId));
    }

    public Task<IntegrationConnection?> GetIntegrationAsync(Guid id, CancellationToken ct)
    {
        return Task.FromResult(IntegrationConnections.FirstOrDefault(i => i.Id == id));
    }

    public Task<IntegrationConnection?> GetIntegrationByEstablishmentAsync(
        Guid establishmentId,
        CancellationToken ct
    )
    {
        var map = EstablishmentIntegrations.FirstOrDefault(m => m.EstablishmentId == establishmentId);
        if (map is null)
        {
            return Task.FromResult<IntegrationConnection?>(null);
        }

        return Task.FromResult(
            IntegrationConnections.FirstOrDefault(i =>
                i.Id == map.IntegrationConnectionId && i.Status != "Archived"
            )
        );
    }

    public Task AddIntegrationConnectionAsync(IntegrationConnection connection, CancellationToken ct)
    {
        IntegrationConnections.Add(connection);
        return Task.CompletedTask;
    }

    public Task UpdateIntegrationConnectionAsync(IntegrationConnection connection, CancellationToken ct)
    {
        var idx = IntegrationConnections.FindIndex(i => i.Id == connection.Id);
        if (idx >= 0)
        {
            IntegrationConnections[idx] = connection;
        }

        return Task.CompletedTask;
    }

    public Task DeleteIntegrationConnectionAsync(Guid id, CancellationToken ct)
    {
        IntegrationConnections.FirstOrDefault(i => i.Id == id)?.Archive();
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<IntegrationEstablishmentView>> ListIntegrationEstablishmentsAsync(
        IReadOnlyCollection<Guid> integrationIds,
        CancellationToken ct
    )
    {
        return Task.FromResult<IReadOnlyList<IntegrationEstablishmentView>>(
            (
                from map in EstablishmentIntegrations
                join establishment in Establishments on map.EstablishmentId equals establishment.Id
                where integrationIds.Contains(map.IntegrationConnectionId)
                orderby establishment.Name
                select new IntegrationEstablishmentView(
                    map.IntegrationConnectionId,
                    map.EstablishmentId,
                    establishment.Name
                )
            ).ToList()
        );
    }

    public Task<IReadOnlyList<EstablishmentOwnerView>> ListEstablishmentOwnersAsync(
        IReadOnlyCollection<Guid> establishmentIds,
        CancellationToken ct
    )
    {
        return Task.FromResult<IReadOnlyList<EstablishmentOwnerView>>(
            Establishments
                .Where(x => establishmentIds.Contains(x.Id))
                .Select(x => new EstablishmentOwnerView(x.Id, x.OrganizationId))
                .ToList()
        );
    }

    public Task<IReadOnlyList<Guid>> ListEstablishmentIdsForIntegrationAsync(
        Guid integrationId,
        CancellationToken ct
    )
    {
        var list = EstablishmentIntegrations
            .Where(m => m.IntegrationConnectionId == integrationId)
            .Select(m => m.EstablishmentId)
            .ToList();
        return Task.FromResult<IReadOnlyList<Guid>>(list);
    }

    public Task SetEstablishmentIntegrationsAsync(
        Guid integrationId,
        IEnumerable<Guid> establishmentIds,
        CancellationToken ct
    )
    {
        EstablishmentIntegrations.RemoveAll(m => m.IntegrationConnectionId == integrationId);
        foreach (var estId in establishmentIds.Distinct())
        {
            EstablishmentIntegrations.RemoveAll(m => m.EstablishmentId == estId);
            EstablishmentIntegrations.Add(new EstablishmentIntegration(estId, integrationId));
        }

        return Task.CompletedTask;
    }

    public Task<T> ExecuteInTransactionAsync<T>(Func<Task<T>> operation, CancellationToken ct)
    {
        return operation();
    }

    public Task ExecuteInTransactionAsync(Func<Task> operation, CancellationToken ct)
    {
        return operation();
    }

    public Task<(long DatabaseSizeBytes, int ActiveConnections)> GetPostgresOperationalMetricsAsync(
        CancellationToken ct
    )
    {
        return Task.FromResult<(long DatabaseSizeBytes, int ActiveConnections)>((1024 * 1024 * 10, 3));
    }

    public IReadOnlyList<DailyMetricPointView>? DailyTelemetry { get; set; }

    public Task<IReadOnlyList<DailyMetricPointView>> GetRealDailyTelemetryPointsAsync(
        Guid? organizationId,
        int days,
        CancellationToken ct
    )
    {
        if (DailyTelemetry is { } telemetry)
        {
            return Task.FromResult<IReadOnlyList<DailyMetricPointView>>(telemetry.TakeLast(days).ToList());
        }

        var list = new List<DailyMetricPointView>();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        for (var i = days - 1; i >= 0; i--)
        {
            var date = today.AddDays(-i);
            list.Add(new DailyMetricPointView(date, 5, 2, 1, 10, 4));
        }

        return Task.FromResult<IReadOnlyList<DailyMetricPointView>>(list);
    }

    public Dictionary<Guid, OrganizationActivityView> Activity { get; } = [];

    public Task<IReadOnlyDictionary<Guid, OrganizationActivityView>> GetOrganizationActivityAsync(
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        return Task.FromResult<IReadOnlyDictionary<Guid, OrganizationActivityView>>(Activity);
    }
}
