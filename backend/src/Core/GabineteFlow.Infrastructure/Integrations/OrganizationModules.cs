using System.Data;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Domain.Commercial;
using GabineteFlow.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Integrations;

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
        await db.Database.ReadOnlyTransactionAsync(ct);
        var company = InstallationCompany.Resolve(await new AdminRepository(db).ListOrganizationsAsync(ct));
        var organizationActive = company?.Id == organizationId && company.Status == OrganizationStatus.Active;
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
            && ModuleCatalog.IsLicensed(active, module);
        await transaction.CommitAsync(ct);
        return licensed;
    }
}
