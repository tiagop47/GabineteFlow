using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Admin.Core.Persistence;

public sealed class AdminRepository(AdminDbContext db) : IAdminRepository
{
    public async Task<IReadOnlyList<Establishment>> ListLeaderEstablishmentsAsync(string userId, CancellationToken ct) =>
        await (from leader in db.OrganizationLeaders.AsNoTracking()
               join establishment in db.Establishments on leader.OrganizationId equals establishment.OrganizationId
               where leader.UserId == userId && leader.Active && establishment.Active
               select establishment).ToListAsync(ct);
    // Organizations
    public async Task<IReadOnlyList<OrganizationView>> ListOrganizationsAsync(CancellationToken ct)
    {
        return await db
            .Organizations.AsNoTracking()
            .OrderBy(o => o.LegalName)
            .Select(o => new OrganizationView(
                o.Id,
                o.LegalName,
                o.TradeName,
                o.VatNumber,
                o.Status,
                o.CreatedAt
            ))
            .ToListAsync(ct);
    }

    public async Task<Organization?> GetOrganizationAsync(Guid id, CancellationToken ct)
    {
        return await db.Organizations.FirstOrDefaultAsync(o => o.Id == id, ct);
    }

    public async Task AddOrganizationAsync(Organization org, CancellationToken ct)
    {
        db.Organizations.Add(org);
        await db.SaveChangesAsync(ct);
    }

    public async Task UpdateOrganizationAsync(Organization org, CancellationToken ct)
    {
        db.Organizations.Update(org);
        await db.SaveChangesAsync(ct);
    }

    // Establishments
    public async Task<IReadOnlyList<EstablishmentView>> ListEstablishmentsAsync(
        Guid organizationId,
        CancellationToken ct
    )
    {
        return await db
            .Establishments.AsNoTracking()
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
            .ToListAsync(ct);
    }

    public async Task<Establishment?> GetEstablishmentAsync(Guid id, CancellationToken ct)
    {
        return await db.Establishments.FirstOrDefaultAsync(e => e.Id == id, ct);
    }

    public async Task AddEstablishmentAsync(Establishment est, CancellationToken ct)
    {
        await using var ownTransaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct) : null;
        db.Establishments.Add(est);

        // Synchronize operational Clinic table atomically
        var clinicExists = await db.OperationalClinics.AnyAsync(c => c.Id == est.Id, ct);
        if (!clinicExists)
        {
            db.OperationalClinics.Add(new OperationalClinic(est.Id, est.Name, est.TimeZone));
        }

        await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "ClinicOrganizations" ("ClinicId", "OrganizationId") VALUES ({est.Id}, {est.OrganizationId})
            ON CONFLICT ("ClinicId") DO NOTHING
            """, ct);
        var owner = await db.Database.SqlQuery<Guid>($"""
            SELECT "OrganizationId" AS "Value" FROM "ClinicOrganizations" WHERE "ClinicId" = {est.Id}
            """).SingleAsync(ct);
        if (owner != est.OrganizationId) throw new GabineteFlow.Admin.Domain.Exceptions.AdminConflictException("O gabinete já pertence a outra organização operacional.");
        if (ownTransaction is not null) await ownTransaction.CommitAsync(ct);
    }

    public async Task UpdateEstablishmentAsync(Establishment est, CancellationToken ct)
    {
        db.Establishments.Update(est);

        var clinic = await db.OperationalClinics.FirstOrDefaultAsync(c => c.Id == est.Id, ct);
        if (clinic is not null)
        {
            clinic.Name = est.Name;
            clinic.TimeZone = est.TimeZone;
        }

        await db.SaveChangesAsync(ct);
    }

    // Subscriptions
    public async Task<Subscription?> GetSubscriptionByOrganizationAsync(
        Guid organizationId,
        CancellationToken ct
    )
    {
        return await db.Subscriptions.FirstOrDefaultAsync(s => s.OrganizationId == organizationId, ct);
    }

    public async Task<Subscription?> GetSubscriptionForUpdateAsync(Guid organizationId, CancellationToken ct)
    {
        if (db.Database.IsRelational())
        {
            return await db
                .Subscriptions.FromSqlInterpolated(
                    $"SELECT * FROM admin.subscriptions WHERE \"OrganizationId\" = {organizationId} FOR UPDATE"
                )
                .FirstOrDefaultAsync(ct);
        }

        return await GetSubscriptionByOrganizationAsync(organizationId, ct);
    }

    public async Task<Subscription?> GetSubscriptionAsync(Guid id, CancellationToken ct)
    {
        return await db.Subscriptions.FirstOrDefaultAsync(s => s.Id == id, ct);
    }

    public async Task AddSubscriptionAsync(Subscription sub, CancellationToken ct)
    {
        db.Subscriptions.Add(sub);
        await db.SaveChangesAsync(ct);
    }

    public async Task UpdateSubscriptionAsync(Subscription sub, CancellationToken ct)
    {
        db.Subscriptions.Update(sub);
        await db.SaveChangesAsync(ct);
    }

    // Modules
    public async Task<IReadOnlyList<SubscriptionModule>> ListModulesAsync(
        Guid subscriptionId,
        CancellationToken ct
    )
    {
        return await db
            .SubscriptionModules.AsNoTracking()
            .Where(m => m.SubscriptionId == subscriptionId)
            .ToListAsync(ct);
    }

    public async Task AddModuleAsync(SubscriptionModule module, CancellationToken ct)
    {
        db.SubscriptionModules.Add(module);
        await db.SaveChangesAsync(ct);
    }

    public async Task UpdateModuleAsync(SubscriptionModule module, CancellationToken ct)
    {
        db.SubscriptionModules.Update(module);
        await db.SaveChangesAsync(ct);
    }

    // User Access
    public async Task<IReadOnlyList<EstablishmentAccess>> ListUserAccessesByOrganizationAsync(
        Guid organizationId,
        CancellationToken ct
    )
    {
        return await db
            .EstablishmentAccesses.AsNoTracking()
            .Where(a => a.OrganizationId == organizationId)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<EstablishmentAccess>> ListUserAccessesByEstablishmentAsync(
        Guid establishmentId,
        CancellationToken ct
    )
    {
        return await db
            .EstablishmentAccesses.AsNoTracking()
            .Where(a => a.EstablishmentId == establishmentId)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<EstablishmentAccess>> ListActiveUserAccessesAsync(
        string userId,
        CancellationToken ct
    )
    {
        return await db
            .EstablishmentAccesses.AsNoTracking()
            .Where(a => a.UserId == userId && a.Active)
            .ToListAsync(ct);
    }

    public async Task<EstablishmentAccess?> GetUserAccessAsync(
        Guid establishmentId,
        string userId,
        CancellationToken ct
    )
    {
        return await db.EstablishmentAccesses.SingleOrDefaultAsync(
            a => a.EstablishmentId == establishmentId && a.UserId == userId,
            ct
        );
    }

    public async Task<int> CountDistinctActiveUsersInOrganizationAsync(
        Guid organizationId,
        CancellationToken ct
    )
    {
        return await OrganizationSeats.ActiveUserIds(db, organizationId).CountAsync(ct);
    }

    public async Task AddUserAccessAsync(EstablishmentAccess access, CancellationToken ct)
    {
        db.EstablishmentAccesses.Add(access);
        await db.SaveChangesAsync(ct);
    }

    public async Task UpdateUserAccessAsync(EstablishmentAccess access, CancellationToken ct)
    {
        db.EstablishmentAccesses.Update(access);
        await db.SaveChangesAsync(ct);
    }

    // Audits
    public async Task AddAuditEntryAsync(CommercialAuditEntry audit, CancellationToken ct)
    {
        db.CommercialAuditEntries.Add(audit);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<CommercialAuditView>> ListAuditEntriesAsync(
        Guid? targetId,
        int limit,
        CancellationToken ct
    )
    {
        var query = db.CommercialAuditEntries.AsNoTracking();

        if (targetId.HasValue)
        {
            query = query.Where(a => a.TargetId == targetId.Value);
        }

        return await query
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
            .ToListAsync(ct);
    }

    // Integrations
    public async Task<IReadOnlyList<IntegrationConnection>> ListIntegrationsByOrganizationAsync(
        Guid organizationId,
        CancellationToken ct
    )
    {
        return await db
            .IntegrationConnections.AsNoTracking()
            .Where(i => i.OrganizationId == organizationId)
            .OrderBy(i => i.Name)
            .ToListAsync(ct);
    }

    public async Task<IntegrationConnection?> GetIntegrationAsync(Guid id, CancellationToken ct)
    {
        return await db.IntegrationConnections.FirstOrDefaultAsync(i => i.Id == id, ct);
    }

    public async Task<IntegrationConnection?> GetIntegrationByEstablishmentAsync(
        Guid establishmentId,
        CancellationToken ct
    )
    {
        return await (
            from map in db.EstablishmentIntegrations
            join conn in db.IntegrationConnections on map.IntegrationConnectionId equals conn.Id
            where map.EstablishmentId == establishmentId && conn.Status != "Archived"
            select conn
        ).FirstOrDefaultAsync(ct);
    }

    public async Task AddIntegrationConnectionAsync(IntegrationConnection connection, CancellationToken ct)
    {
        db.IntegrationConnections.Add(connection);
        await db.SaveChangesAsync(ct);
    }

    public async Task UpdateIntegrationConnectionAsync(IntegrationConnection connection, CancellationToken ct)
    {
        db.IntegrationConnections.Update(connection);
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteIntegrationConnectionAsync(Guid id, CancellationToken ct)
    {
        var conn = await db.IntegrationConnections.FirstOrDefaultAsync(i => i.Id == id, ct);
        if (conn is not null)
            conn.Archive();

        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<Guid>> ListEstablishmentIdsForIntegrationAsync(
        Guid integrationId,
        CancellationToken ct
    )
    {
        return await db
            .EstablishmentIntegrations.AsNoTracking()
            .Where(m => m.IntegrationConnectionId == integrationId)
            .Select(m => m.EstablishmentId)
            .ToListAsync(ct);
    }

    public async Task SetEstablishmentIntegrationsAsync(
        Guid integrationId,
        IEnumerable<Guid> establishmentIds,
        CancellationToken ct
    )
    {
        var existing = await db
            .EstablishmentIntegrations.Where(m => m.IntegrationConnectionId == integrationId)
            .ToListAsync(ct);
        db.EstablishmentIntegrations.RemoveRange(existing);

        foreach (var estId in establishmentIds.Distinct())
        {
            var priorEstIntegrations = await db
                .EstablishmentIntegrations.Where(m => m.EstablishmentId == estId)
                .ToListAsync(ct);
            db.EstablishmentIntegrations.RemoveRange(priorEstIntegrations);

            db.EstablishmentIntegrations.Add(new EstablishmentIntegration(estId, integrationId));
        }

        await db.SaveChangesAsync(ct);
    }

    // Transaction & Concurrency
    public async Task<T> ExecuteInTransactionAsync<T>(Func<Task<T>> operation, CancellationToken ct)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var result = await operation();
            await tx.CommitAsync(ct);
            return result;
        });
    }

    public async Task ExecuteInTransactionAsync(Func<Task> operation, CancellationToken ct)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await operation();
            await tx.CommitAsync(ct);
        });
    }
}
