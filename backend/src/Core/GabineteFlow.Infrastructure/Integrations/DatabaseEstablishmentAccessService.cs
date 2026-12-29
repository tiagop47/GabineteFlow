using System.Data;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Integrations;

/// <summary>
///     Composes the administrative decision using a separate read-only connection.
///     A fresh context and one snapshot prevent tracked entities or inter-query changes from
///     mixing memberships, organizations and subscriptions from different points in time.
/// </summary>
public sealed class DatabaseEstablishmentAccessService(string connectionString, TimeProvider clock)
    : IEstablishmentAccessService,
        IEstablishmentDirectory
{
    public async Task<EstablishmentAccessResult> ResolveContextAsync(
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
        await db.Database.ReadOnlyTransactionAsync(ct);
        var provider = new EstablishmentAccessService(new AdminRepository(db), clock);
        var result = await provider.ResolveContextAsync(userId, establishmentId, ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    public async Task<IReadOnlyList<EstablishmentExecutionContext>> ResolveAllAsync(
        string userId,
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
        await db.Database.ReadOnlyTransactionAsync(ct);
        var result = await new EstablishmentAccessService(new AdminRepository(db), clock).ResolveAllAsync(
            userId,
            ct
        );
        await transaction.CommitAsync(ct);
        return result;
    }

    public async Task<IReadOnlyList<EstablishmentChoice>> ListAsync(string userId, CancellationToken ct)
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
        if (company is null || company.Status != OrganizationStatus.Active)
        {
            return [];
        }

        var memberships =
            from access in db.EstablishmentAccesses
            join establishment in db.Establishments on access.EstablishmentId equals establishment.Id
            where
                access.UserId == userId
                && access.OrganizationId == company.Id
                && establishment.OrganizationId == company.Id
                && access.Active
                && establishment.Active
            select establishment;
        var led =
            from leader in db.OrganizationLeaders
            join establishment in db.Establishments
                on leader.OrganizationId equals establishment.OrganizationId
            where
                leader.UserId == userId
                && leader.OrganizationId == company.Id
                && leader.Active
                && establishment.Active
            select establishment;
        var subscription = await db.Subscriptions.SingleOrDefaultAsync(
            x => x.OrganizationId == company.Id,
            ct
        );
        var operational = subscription?.IsOperational(clock.GetUtcNow()) == true;
        var result = await memberships
            .Union(led)
            .OrderBy(x => x.Name)
            .Select(x => new EstablishmentChoice(x.Id, company.Id, company.LegalName, x.Name)
            {
                Operational = operational,
            })
            .ToListAsync(ct);
        await transaction.CommitAsync(ct);
        return result;
    }
}
