using System.Data;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Api.Tenancy;

/// <summary>Single-clinic installations (Tenancy:Enabled=false) have no subscriptions: every module is available.</summary>
public sealed class StandaloneOrganizationModules : IOrganizationModules
{
    public Task<bool> HasModuleAsync(Guid organizationId, string module, CancellationToken ct) =>
        Task.FromResult(GabineteFlow.Domain.Commercial.ModuleCatalog.Find(module) is not null);
}

/// <summary>Multi-tenant mode without an entitlements connection: fail closed, like the authenticated pipeline.</summary>
public sealed class UnavailableOrganizationModules : IOrganizationModules
{
    public Task<bool> HasModuleAsync(Guid organizationId, string module, CancellationToken ct) =>
        Task.FromResult(false);
}

/// <summary>Same rule as TenantEntitlementService: operational subscription and an active organization-wide module,
/// read on the entitlements read-only connection in one snapshot.</summary>
public sealed class DatabaseOrganizationModules(string connectionString, TimeProvider clock)
    : IOrganizationModules
{
    public async Task<bool> HasModuleAsync(Guid organizationId, string module, CancellationToken ct)
    {
        var options = new DbContextOptionsBuilder<AdminDbContext>()
            .UseNpgsql(connectionString, o => o.CommandTimeout(5))
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;
        await using var db = new AdminDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.RepeatableRead,
            ct
        );
        await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", ct);
        var organizationActive = await db.Organizations.AnyAsync(
            x => x.Id == organizationId && x.Status == OrganizationStatus.Active,
            ct
        );
        var subscription = await db.Subscriptions.FirstOrDefaultAsync(
            x => x.OrganizationId == organizationId,
            ct
        );
        var active = subscription is null
            ? new List<string>()
            : await db
                .SubscriptionModules.Where(x =>
                    x.SubscriptionId == subscription.Id
                    && x.Active
                    && x.Scope == ModuleScope.Organization
                    && x.EstablishmentId == null
                )
                .Select(x => x.ModuleCode)
                .ToListAsync(ct);
        var licensed =
            organizationActive
            && subscription is not null
            && subscription.IsOperational(clock.GetUtcNow())
            && GabineteFlow.Domain.Commercial.ModuleCatalog.IsLicensed(active, module);
        await transaction.CommitAsync(ct);
        return licensed;
    }
}
