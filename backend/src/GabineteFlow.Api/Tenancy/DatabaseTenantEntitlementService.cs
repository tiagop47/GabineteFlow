using System.Data;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Api.Tenancy;

/// <summary>Composes the administrative decision using a separate read-only connection.
/// A fresh context and one snapshot prevent tracked entities or inter-query changes from
/// mixing memberships, organizations and subscriptions from different points in time.</summary>
public sealed class DatabaseTenantEntitlementService(string connectionString, TimeProvider clock)
    : ITenantEntitlementService, ITenantEstablishmentDirectory
{
    public async Task<TenantResolution> ResolveContextAsync(string userId, Guid? establishmentId, CancellationToken ct)
    {
        var options = new DbContextOptionsBuilder<AdminDbContext>()
            .UseNpgsql(connectionString, o => o.CommandTimeout(5))
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;
        await using var db = new AdminDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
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
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking).Options;
        await using var db = new AdminDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", ct);
        var rows = await (
            from access in db.EstablishmentAccesses
            join establishment in db.Establishments on access.EstablishmentId equals establishment.Id
            join organization in db.Organizations on establishment.OrganizationId equals organization.Id
            where access.UserId == userId && access.Active && establishment.Active
                && access.OrganizationId == organization.Id && organization.Status == OrganizationStatus.Active
            orderby organization.LegalName, establishment.Name
            select new TenantEstablishmentView(establishment.Id, organization.Id, organization.LegalName, establishment.Name)
        ).ToListAsync(ct);
        await transaction.CommitAsync(ct);
        return rows;
    }
}
