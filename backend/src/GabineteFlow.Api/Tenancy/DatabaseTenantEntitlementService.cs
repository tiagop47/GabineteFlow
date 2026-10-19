using System.Data;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Api.Tenancy;

/// <summary>Composes the administrative decision using a separate read-only connection.
/// A fresh context and one snapshot prevent tracked entities or inter-query changes from
/// mixing memberships, organizations and subscriptions from different points in time.</summary>
public sealed class DatabaseTenantEntitlementService(string connectionString, TimeProvider clock)
    : ITenantEntitlementService,
        ITenantEstablishmentDirectory
{
    public async Task<TenantResolution> ResolveContextAsync(
        string userId,
        Guid? establishmentId,
        CancellationToken ct
    )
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
        var provider = new TenantEntitlementService(new AdminRepository(db), clock);
        var result = await provider.ResolveContextAsync(userId, establishmentId, ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    public async Task<IReadOnlyList<TenantEstablishmentView>> ListAsync(string userId, CancellationToken ct)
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

        var memberships = (
            from access in db.EstablishmentAccesses
            join establishment in db.Establishments on access.EstablishmentId equals establishment.Id
            join organization in db.Organizations on establishment.OrganizationId equals organization.Id
            where
                access.UserId == userId
                && access.OrganizationId == organization.Id
                && access.Active
                && establishment.Active
                && organization.Status == OrganizationStatus.Active
            select new
            {
                establishment.Id,
                OrganizationId = organization.Id,
                OrganizationName = organization.LegalName,
                establishment.Name,
            }
        );
        var leaders =
            from leader in db.OrganizationLeaders
            join establishment in db.Establishments
                on leader.OrganizationId equals establishment.OrganizationId
            join organization in db.Organizations on leader.OrganizationId equals organization.Id
            where
                leader.UserId == userId
                && leader.Active
                && establishment.Active
                && organization.Status == OrganizationStatus.Active
            select new
            {
                establishment.Id,
                OrganizationId = organization.Id,
                OrganizationName = organization.LegalName,
                establishment.Name,
            };
        var rows = await memberships
            .Union(leaders)
            .OrderBy(x => x.OrganizationName)
            .ThenBy(x => x.Name)
            .Select(x => new TenantEstablishmentView(x.Id, x.OrganizationId, x.OrganizationName, x.Name))
            .ToListAsync(ct);
        var organizations = rows.Select(x => x.OrganizationId).Distinct().ToArray();
        var subscriptions = await db
            .Subscriptions.AsNoTracking()
            .Where(x => organizations.Contains(x.OrganizationId))
            .ToListAsync(ct);
        var now = clock.GetUtcNow();
        var operational = subscriptions
            .Where(x => x.IsOperational(now))
            .Select(x => x.OrganizationId)
            .ToHashSet();

        await transaction.CommitAsync(ct);
        return rows.Select(x => x with { Operational = operational.Contains(x.OrganizationId) }).ToArray();
    }
}
