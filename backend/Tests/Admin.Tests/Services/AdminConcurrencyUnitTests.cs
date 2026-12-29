using GabineteFlow.Admin.Api.Middleware;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Tests.Fakes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class AdminConcurrencyUnitTests
{
    private sealed class TrackingAdminRepository(InMemoryAdminRepository inner) : IAdminRepository
    {
        public int TransactionCount { get; private set; }
        public int SubscriptionForUpdateCount { get; private set; }
        public int InsideTransactionDepth { get; private set; }
        public bool SubscriptionLockedInsideTransaction { get; private set; }

        public async Task<T> ExecuteInTransactionAsync<T>(Func<Task<T>> operation, CancellationToken ct)
        {
            TransactionCount++;
            InsideTransactionDepth++;
            try
            {
                return await inner.ExecuteInTransactionAsync(operation, ct);
            }
            finally
            {
                InsideTransactionDepth--;
            }
        }

        public async Task ExecuteInTransactionAsync(Func<Task> operation, CancellationToken ct)
        {
            TransactionCount++;
            InsideTransactionDepth++;
            try
            {
                await inner.ExecuteInTransactionAsync(operation, ct);
            }
            finally
            {
                InsideTransactionDepth--;
            }
        }

        public Task<Subscription?> GetSubscriptionForUpdateAsync(Guid organizationId, CancellationToken ct)
        {
            SubscriptionForUpdateCount++;
            if (InsideTransactionDepth > 0)
            {
                SubscriptionLockedInsideTransaction = true;
            }

            return inner.GetSubscriptionForUpdateAsync(organizationId, ct);
        }

        public Task<IReadOnlyList<UserAccessView>> ListUserAccessViewsAsync(
            Guid organizationId,
            Guid? establishmentId,
            CancellationToken ct
        )
        {
            return inner.ListUserAccessViewsAsync(organizationId, establishmentId, ct);
        }

        public Task<OrganizationView?> GetOrganizationViewAsync(Guid organizationId, CancellationToken ct)
        {
            return inner.GetOrganizationViewAsync(organizationId, ct);
        }

        public Task<EstablishmentView?> GetEstablishmentViewAsync(
            Guid organizationId,
            Guid establishmentId,
            CancellationToken ct
        )
        {
            return inner.GetEstablishmentViewAsync(organizationId, establishmentId, ct);
        }

        public Task<IReadOnlyList<AuthorizationOrganization>> ListAuthorizationOrganizationsAsync(
            CancellationToken ct
        )
        {
            return inner.ListAuthorizationOrganizationsAsync(ct);
        }

        public Task<IReadOnlyList<AuthorizedEstablishment>> ListAuthorizedEstablishmentsAsync(
            string userId,
            Guid organizationId,
            CancellationToken ct
        )
        {
            return inner.ListAuthorizedEstablishmentsAsync(userId, organizationId, ct);
        }

        public Task<AuthorizationSubscription?> GetAuthorizationSubscriptionAsync(
            Guid organizationId,
            CancellationToken ct
        )
        {
            return inner.GetAuthorizationSubscriptionAsync(organizationId, ct);
        }

        public Task<IReadOnlyList<string>> ListAuthorizationModulesAsync(
            Guid subscriptionId,
            CancellationToken ct
        )
        {
            return inner.ListAuthorizationModulesAsync(subscriptionId, ct);
        }

        public Task<IReadOnlyList<OrganizationView>> ListOrganizationsAsync(CancellationToken ct)
        {
            return inner.ListOrganizationsAsync(ct);
        }

        public Task<Organization?> GetOrganizationAsync(Guid id, CancellationToken ct)
        {
            return inner.GetOrganizationAsync(id, ct);
        }

        public Task AddOrganizationAsync(Organization org, CancellationToken ct)
        {
            return inner.AddOrganizationAsync(org, ct);
        }

        public Task UpdateOrganizationAsync(Organization org, CancellationToken ct)
        {
            return inner.UpdateOrganizationAsync(org, ct);
        }

        public Task<IReadOnlyList<EstablishmentView>> ListEstablishmentsAsync(
            Guid organizationId,
            CancellationToken ct
        )
        {
            return inner.ListEstablishmentsAsync(organizationId, ct);
        }

        public Task<Establishment?> GetEstablishmentAsync(Guid id, CancellationToken ct)
        {
            return inner.GetEstablishmentAsync(id, ct);
        }

        public Task AddEstablishmentAsync(Establishment est, CancellationToken ct)
        {
            return inner.AddEstablishmentAsync(est, ct);
        }

        public Task UpdateEstablishmentAsync(Establishment est, CancellationToken ct)
        {
            return inner.UpdateEstablishmentAsync(est, ct);
        }

        public Task<Subscription?> GetSubscriptionByOrganizationAsync(
            Guid organizationId,
            CancellationToken ct
        )
        {
            return inner.GetSubscriptionByOrganizationAsync(organizationId, ct);
        }

        public Task<Subscription?> GetSubscriptionAsync(Guid id, CancellationToken ct)
        {
            return inner.GetSubscriptionAsync(id, ct);
        }

        public Task AddSubscriptionAsync(Subscription sub, CancellationToken ct)
        {
            return inner.AddSubscriptionAsync(sub, ct);
        }

        public Task UpdateSubscriptionAsync(Subscription sub, CancellationToken ct)
        {
            return inner.UpdateSubscriptionAsync(sub, ct);
        }

        public Task<IReadOnlyList<SubscriptionModule>> ListModulesAsync(
            Guid subscriptionId,
            CancellationToken ct
        )
        {
            return inner.ListModulesAsync(subscriptionId, ct);
        }

        public Task AddModuleAsync(SubscriptionModule module, CancellationToken ct)
        {
            return inner.AddModuleAsync(module, ct);
        }

        public Task UpdateModuleAsync(SubscriptionModule module, CancellationToken ct)
        {
            return inner.UpdateModuleAsync(module, ct);
        }

        public Task<IReadOnlyList<EstablishmentAccess>> ListUserAccessesByOrganizationAsync(
            Guid organizationId,
            CancellationToken ct
        )
        {
            return inner.ListUserAccessesByOrganizationAsync(organizationId, ct);
        }

        public Task<IReadOnlyList<EstablishmentAccess>> ListUserAccessesByEstablishmentAsync(
            Guid establishmentId,
            CancellationToken ct
        )
        {
            return inner.ListUserAccessesByEstablishmentAsync(establishmentId, ct);
        }

        public Task<IReadOnlyList<EstablishmentAccess>> ListActiveUserAccessesAsync(
            string userId,
            CancellationToken ct
        )
        {
            return inner.ListActiveUserAccessesAsync(userId, ct);
        }

        public Task<EstablishmentAccess?> GetUserAccessAsync(
            Guid establishmentId,
            string userId,
            CancellationToken ct
        )
        {
            return inner.GetUserAccessAsync(establishmentId, userId, ct);
        }

        public Task<int> CountDistinctActiveUsersInOrganizationAsync(
            Guid organizationId,
            CancellationToken ct
        )
        {
            return inner.CountDistinctActiveUsersInOrganizationAsync(organizationId, ct);
        }

        public Task AddUserAccessAsync(EstablishmentAccess access, CancellationToken ct)
        {
            return inner.AddUserAccessAsync(access, ct);
        }

        public Task UpdateUserAccessAsync(EstablishmentAccess access, CancellationToken ct)
        {
            return inner.UpdateUserAccessAsync(access, ct);
        }

        public Task AddAuditEntryAsync(CommercialAuditEntry audit, CancellationToken ct)
        {
            return inner.AddAuditEntryAsync(audit, ct);
        }

        public Task<IReadOnlyList<CommercialAuditView>> ListAuditEntriesAsync(
            Guid? targetId,
            int limit,
            CancellationToken ct
        )
        {
            return inner.ListAuditEntriesAsync(targetId, limit, ct);
        }

        public Task<IReadOnlyList<IntegrationConnection>> ListIntegrationsByOrganizationAsync(
            Guid organizationId,
            CancellationToken ct
        )
        {
            return inner.ListIntegrationsByOrganizationAsync(organizationId, ct);
        }

        public Task<bool> HasUnresolvedSmsSubmissionsAsync(Guid organizationId, CancellationToken ct)
        {
            return inner.HasUnresolvedSmsSubmissionsAsync(organizationId, ct);
        }

        public Task<IReadOnlyList<Guid>> ListOpenUnknownSmsAsync(Guid organizationId, CancellationToken ct)
        {
            return inner.ListOpenUnknownSmsAsync(organizationId, ct);
        }

        public Task<IReadOnlyList<Guid>> CloseUnknownSmsWithoutResendAsync(
            Guid organizationId,
            DateTimeOffset closedAt,
            Guid[] reviewedIds,
            CancellationToken ct
        )
        {
            return inner.CloseUnknownSmsWithoutResendAsync(organizationId, closedAt, reviewedIds, ct);
        }

        public Task<IntegrationConnection?> GetIntegrationAsync(Guid id, CancellationToken ct)
        {
            return inner.GetIntegrationAsync(id, ct);
        }

        public Task<IntegrationConnection?> GetIntegrationByEstablishmentAsync(
            Guid establishmentId,
            CancellationToken ct
        )
        {
            return inner.GetIntegrationByEstablishmentAsync(establishmentId, ct);
        }

        public Task AddIntegrationConnectionAsync(IntegrationConnection connection, CancellationToken ct)
        {
            return inner.AddIntegrationConnectionAsync(connection, ct);
        }

        public Task UpdateIntegrationConnectionAsync(IntegrationConnection connection, CancellationToken ct)
        {
            return inner.UpdateIntegrationConnectionAsync(connection, ct);
        }

        public Task DeleteIntegrationConnectionAsync(Guid id, CancellationToken ct)
        {
            return inner.DeleteIntegrationConnectionAsync(id, ct);
        }

        public Task<IReadOnlyList<IntegrationEstablishmentView>> ListIntegrationEstablishmentsAsync(
            IReadOnlyCollection<Guid> integrationIds,
            CancellationToken ct
        )
        {
            return inner.ListIntegrationEstablishmentsAsync(integrationIds, ct);
        }

        public Task<IReadOnlyList<EstablishmentOwnerView>> ListEstablishmentOwnersAsync(
            IReadOnlyCollection<Guid> establishmentIds,
            CancellationToken ct
        )
        {
            return inner.ListEstablishmentOwnersAsync(establishmentIds, ct);
        }

        public Task<IReadOnlyList<Guid>> ListEstablishmentIdsForIntegrationAsync(
            Guid integrationId,
            CancellationToken ct
        )
        {
            return inner.ListEstablishmentIdsForIntegrationAsync(integrationId, ct);
        }

        public Task SetEstablishmentIntegrationsAsync(
            Guid integrationId,
            IEnumerable<Guid> establishmentIds,
            CancellationToken ct
        )
        {
            return inner.SetEstablishmentIntegrationsAsync(integrationId, establishmentIds, ct);
        }

        public Task<(long DatabaseSizeBytes, int ActiveConnections)> GetPostgresOperationalMetricsAsync(
            CancellationToken ct
        )
        {
            return inner.GetPostgresOperationalMetricsAsync(ct);
        }

        public Task<IReadOnlyList<DailyMetricPointView>> GetRealDailyTelemetryPointsAsync(
            Guid? organizationId,
            int days,
            CancellationToken ct
        )
        {
            return inner.GetRealDailyTelemetryPointsAsync(organizationId, days, ct);
        }

        public Task<IReadOnlyDictionary<Guid, OrganizationActivityView>> GetOrganizationActivityAsync(
            DateTimeOffset now,
            CancellationToken ct
        )
        {
            return inner.GetOrganizationActivityAsync(now, ct);
        }
    }

    [Fact]
    public async Task SubscriptionAdminService_runs_mutations_inside_transaction_with_subscription_for_update()
    {
        var inner = new InMemoryAdminRepository();
        var repo = new TrackingAdminRepository(inner);
        var orgId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var sub = new Subscription(
            Guid.NewGuid(),
            orgId,
            SubscriptionStatus.Active,
            now.AddDays(-1),
            now.AddDays(30),
            5
        );
        inner.Subscriptions.Add(sub);
        inner.SubscriptionModules.Add(
            new SubscriptionModule(Guid.NewGuid(), sub.Id, "Core", ModuleScope.Organization, null, now)
        );
        var service = new SubscriptionAdminService(repo, repo, repo, TimeProvider.System);

        await service.AssignModuleAsync("actor", orgId, new AssignModuleRequest("Communications"), default);
        await service.RevokeModuleAsync("actor", orgId, "Communications", null, default);
        await service.SuspendSubscriptionAsync(
            "actor",
            orgId,
            new SuspendSubscriptionRequest("Manutenção"),
            default
        );
        await service.ReactivateSubscriptionAsync("actor", orgId, now.AddMonths(2), default);

        Assert.Equal(4, repo.TransactionCount);
        Assert.Equal(4, repo.SubscriptionForUpdateCount);
        Assert.True(repo.SubscriptionLockedInsideTransaction);
    }

    [Fact]
    public async Task AdminApplicationService_wraps_establishment_creation_and_access_revocation_in_locked_transactions()
    {
        var inner = new InMemoryAdminRepository();
        var repo = new TrackingAdminRepository(inner);
        var now = DateTimeOffset.UtcNow;
        var org = new Organization(Guid.NewGuid(), "Clinica Lda", null, null, now);
        inner.Organizations.Add(org);
        var sub = new Subscription(
            Guid.NewGuid(),
            org.Id,
            SubscriptionStatus.Active,
            now.AddDays(-1),
            now.AddDays(30),
            5
        );
        inner.Subscriptions.Add(sub);
        var service = new AdminApplicationService(repo, TimeProvider.System);

        var est = await service.CreateEstablishmentAsync(
            "actor",
            org.Id,
            new CreateEstablishmentRequest("Filial Norte", "Europe/Lisbon"),
            default
        );
        await service.AssociateUserAsync(
            "actor",
            org.Id,
            est.Id,
            new AssociateUserRequest("user-1", EstablishmentRole.Reception),
            default
        );
        await service.RevokeUserAccessAsync("actor", org.Id, est.Id, "user-1", default);

        Assert.Equal(3, repo.TransactionCount);
        Assert.Equal(3, repo.SubscriptionForUpdateCount);
        Assert.True(repo.SubscriptionLockedInsideTransaction);
    }

    [Fact]
    public void Admin_entities_increment_version_on_mutation()
    {
        var now = DateTimeOffset.UtcNow;
        var org = new Organization(Guid.NewGuid(), "Clinica", null, null, now);
        Assert.Equal(1, org.Version);
        org.UpdateDetails("Clinica 2", "Marca", "123456789");
        Assert.Equal(2, org.Version);

        var est = new Establishment(Guid.NewGuid(), org.Id, "Sede", "Europe/Lisbon", now);
        Assert.Equal(1, est.Version);
        est.UpdateDetails("Sede 2", "UTC");
        Assert.Equal(2, est.Version);
        est.Deactivate();
        Assert.Equal(3, est.Version);

        var conn = new IntegrationConnection(
            Guid.NewGuid(),
            org.Id,
            "XD",
            IntegrationProvider.Xd,
            "enc-1",
            now
        );
        Assert.Equal(1, conn.Version);
        conn.Reconfigure("XD 2", "enc-2");
        Assert.Equal(2, conn.Version);
        conn.Archive();
        Assert.Equal(3, conn.Version);
    }

    [Theory]
    [InlineData("40001")]
    [InlineData("40P01")]
    [InlineData("55P03")]
    public async Task AdminExceptionHandler_maps_transient_postgres_errors_to_503_with_retry_after(
        string sqlState
    )
    {
        var handler = new AdminExceptionHandler(
            NullLogger<AdminExceptionHandler>.Instance,
            new GabineteFlow.Admin.Core.Hosting.PersistenceFailureClassifier()
        );
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Response.Body = new MemoryStream();
        var ex = new PostgresException("transient", "ERROR", "ERROR", sqlState);

        var handled = await handler.TryHandleAsync(context, ex, default);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
        Assert.Equal("1", context.Response.Headers.RetryAfter.ToString());
    }
}
