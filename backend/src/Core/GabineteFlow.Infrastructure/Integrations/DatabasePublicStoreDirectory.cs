using System.Data;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Integrations;

/// <summary>
///     Resolves the installation company and its active establishments in one read-only snapshot,
///     following the same fail-closed rule as the staff-side establishment directory.
/// </summary>
public sealed class DatabasePublicStoreDirectory(string connectionString) : IPublicStoreDirectory
{
    public async Task<PublicStoreScope?> GetScopeAsync(CancellationToken ct)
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
        PublicStoreScope? scope = null;
        if (company is { Status: OrganizationStatus.Active })
        {
            var clinicIds = await db
                .Establishments.AsNoTracking()
                .Where(x => x.OrganizationId == company.Id && x.Active)
                .OrderBy(x => x.Name)
                .Select(x => x.Id)
                .ToListAsync(ct);
            scope = new PublicStoreScope(company.Id, clinicIds, company.TradeName ?? company.LegalName);
        }

        await transaction.CommitAsync(ct);
        return scope;
    }

    public async Task<bool> IsActiveAsync(Guid establishmentId, CancellationToken ct)
    {
        var options = new DbContextOptionsBuilder<AdminDbContext>()
            .UseNpgsql(connectionString, o => o.CommandTimeout(5))
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;
        await using var db = new AdminDbContext(options);
        var active = await db
            .Establishments.AsNoTracking()
            .Where(x => x.Id == establishmentId)
            .Select(x => (bool?)x.Active)
            .SingleOrDefaultAsync(ct);
        return active != false;
    }
}
