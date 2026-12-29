using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace GabineteFlow.Admin.Core.Persistence;

public sealed class AdminRepository(AdminDbContext db) : IAdminRepository
{
    public async Task<IReadOnlyList<UserAccessView>> ListUserAccessViewsAsync(
        Guid organizationId,
        Guid? establishmentId,
        CancellationToken ct
    )
    {
        return await db
            .EstablishmentAccesses.AsNoTracking()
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
            .ToListAsync(ct);
    }

    public Task<OrganizationView?> GetOrganizationViewAsync(Guid organizationId, CancellationToken ct)
    {
        return db
            .Organizations.AsNoTracking()
            .Where(x => x.Id == organizationId)
            .Select(x => new OrganizationView(
                x.Id,
                x.LegalName,
                x.TradeName,
                x.VatNumber,
                x.Status,
                x.CreatedAt
            ))
            .SingleOrDefaultAsync(ct);
    }

    public Task<EstablishmentView?> GetEstablishmentViewAsync(
        Guid organizationId,
        Guid establishmentId,
        CancellationToken ct
    )
    {
        return db
            .Establishments.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.Id == establishmentId)
            .Select(x => new EstablishmentView(
                x.Id,
                x.OrganizationId,
                x.Name,
                x.TimeZone,
                x.Active,
                x.CreatedAt
            ))
            .SingleOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<AuthorizationOrganization>> ListAuthorizationOrganizationsAsync(
        CancellationToken ct
    )
    {
        return await db
            .Organizations.AsNoTracking()
            .OrderBy(x => x.Id)
            .Take(2)
            .Select(x => new AuthorizationOrganization(x.Id, x.Status))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<AuthorizedEstablishment>> ListAuthorizedEstablishmentsAsync(
        string userId,
        Guid organizationId,
        CancellationToken ct
    )
    {
        return await (
            from establishment in db.Establishments.AsNoTracking()
            let leader = db.OrganizationLeaders.Any(x =>
                x.OrganizationId == organizationId && x.UserId == userId && x.Active
            )
            where
                establishment.OrganizationId == organizationId
                && establishment.Active
                && (
                    leader
                    || db.EstablishmentAccesses.Any(x =>
                        x.OrganizationId == organizationId
                        && x.EstablishmentId == establishment.Id
                        && x.UserId == userId
                        && x.Active
                    )
                )
            select new AuthorizedEstablishment(
                establishment.Id,
                leader
                    ? EstablishmentRole.Admin
                    : db
                        .EstablishmentAccesses.Where(x =>
                            x.OrganizationId == organizationId
                            && x.EstablishmentId == establishment.Id
                            && x.UserId == userId
                            && x.Active
                        )
                        .Select(x => x.Role)
                        .Single(),
                leader
            )
        ).ToListAsync(ct);
    }

    public Task<AuthorizationSubscription?> GetAuthorizationSubscriptionAsync(
        Guid organizationId,
        CancellationToken ct
    )
    {
        return db
            .Subscriptions.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId)
            .Select(x => new AuthorizationSubscription(
                x.Id,
                x.Status,
                x.StartsAt,
                x.CurrentPeriodEnd,
                x.GracePeriodDays
            ))
            .SingleOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<string>> ListAuthorizationModulesAsync(
        Guid subscriptionId,
        CancellationToken ct
    )
    {
        return await db
            .SubscriptionModules.AsNoTracking()
            .Where(x =>
                x.SubscriptionId == subscriptionId
                && x.Active
                && x.Scope == ModuleScope.Organization
                && x.EstablishmentId == null
            )
            .Select(x => x.ModuleCode)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<Establishment>> ListLeaderEstablishmentsAsync(
        string userId,
        CancellationToken ct
    )
    {
        return await (
            from leader in db.OrganizationLeaders.AsNoTracking()
            join establishment in db.Establishments
                on leader.OrganizationId equals establishment.OrganizationId
            where leader.UserId == userId && leader.Active && establishment.Active
            select establishment
        ).ToListAsync(ct);
    }

    // Organizations
    public async Task<IReadOnlyList<OrganizationView>> ListOrganizationsAsync(CancellationToken ct)
    {
        var companies = await db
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
        InstallationCompany.Resolve(companies);
        return companies;
    }

    public async Task<Organization?> GetOrganizationAsync(Guid id, CancellationToken ct)
    {
        var company = InstallationCompany.Resolve(await ListOrganizationsAsync(ct));
        if (company?.Id != id)
        {
            return null;
        }

        return await db.Organizations.FirstOrDefaultAsync(o => o.Id == id, ct);
    }

    public async Task AddOrganizationAsync(Organization org, CancellationToken ct)
    {
        // Serialize initial provisioning, including concurrent requests in separate Admin processes.
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Company provisioning requires a transaction.");
        }

        await db.Database.AdvisoryLockAsync(714290032L, ct);
        if (await db.Organizations.AnyAsync(ct))
        {
            throw new AdminConflictException("A empresa desta instalação já está configurada.");
        }

        db.Organizations.Add(org);
        await db.SaveChangesAsync(ct);
    }

    public async Task UpdateOrganizationAsync(Organization org, CancellationToken ct)
    {
        db.Organizations.Update(org);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException concurrency)
        {
            foreach (var entry in concurrency.Entries)
            {
                await entry.ReloadAsync(ct);
            }

            throw new AdminConflictException(
                "A empresa foi alterada entretanto. Recarregue a página e repita."
            );
        }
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
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        db.Establishments.Add(est);

        // Synchronize operational Clinic table atomically
        var clinicExists = await db.OperationalClinics.AnyAsync(c => c.Id == est.Id, ct);
        if (!clinicExists)
        {
            db.OperationalClinics.Add(new OperationalClinic(est.Id, est.Name, est.TimeZone));
        }

        var owner = await db
            .ClinicOwnerships.Where(x => x.ClinicId == est.Id)
            .Select(x => (Guid?)x.OrganizationId)
            .SingleOrDefaultAsync(ct);
        if (owner is { } existing && existing != est.OrganizationId)
        {
            throw new AdminConflictException("O gabinete já pertence a outra organização operacional.");
        }

        if (owner is null)
        {
            db.ClinicOwnerships.Add(new ClinicOwnership(est.Id, est.OrganizationId));
        }

        await db.SaveChangesAsync(ct);
        if (ownTransaction is not null)
        {
            await ownTransaction.CommitAsync(ct);
        }
    }

    public async Task UpdateEstablishmentAsync(Establishment est, CancellationToken ct)
    {
        await using var ownTransaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        db.Establishments.Update(est);

        var clinic = await db
            .OperationalClinics.Where(c => c.Id == est.Id)
            .ForUpdate()
            .FirstOrDefaultAsync(ct);
        if (clinic is not null)
        {
            clinic.Name = est.Name;
            clinic.TimeZone = est.TimeZone;
            clinic.Version++;
        }

        await db.SaveChangesAsync(ct);
        if (ownTransaction is not null)
        {
            await ownTransaction.CommitAsync(ct);
        }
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
        // Providers without row locks (the in-memory one in tests) ignore the tag.
        return await db
            .Subscriptions.Where(s => s.OrganizationId == organizationId)
            .ForUpdate()
            .FirstOrDefaultAsync(ct);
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

    public Task<bool> HasUnresolvedSmsSubmissionsAsync(Guid organizationId, CancellationToken ct)
    {
        return Communications.SmsAccountChangeGuard.HasUnresolvedSubmissionsAsync(db, organizationId, ct);
    }

    public Task<IReadOnlyList<Guid>> ListOpenUnknownSmsAsync(Guid organizationId, CancellationToken ct)
    {
        return Communications.SmsOperatorDisposition.ListOpenUnknownAsync(db, organizationId, ct);
    }

    public Task<IReadOnlyList<Guid>> CloseUnknownSmsWithoutResendAsync(
        Guid organizationId,
        DateTimeOffset closedAt,
        Guid[] reviewedIds,
        CancellationToken ct
    )
    {
        return Communications.SmsOperatorDisposition.CloseUnknownWithoutResendAsync(
            db,
            organizationId,
            closedAt,
            reviewedIds,
            ct
        );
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
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
            when (ex.InnerException
                    is Npgsql.PostgresException
                    {
                        ConstraintName: "IX_integration_connections_ActiveUSenditPerOrg"
                    }
            )
        {
            throw new AdminConflictException(
                "Esta empresa já tem uma conta uSendit. Edite a ligação existente."
            );
        }
    }

    public async Task UpdateIntegrationConnectionAsync(IntegrationConnection connection, CancellationToken ct)
    {
        // Reconfiguration can return a replacement while the original is still tracked in this request.
        var tracked = db.IntegrationConnections.Local.FirstOrDefault(x => x.Id == connection.Id);
        if (tracked is null)
        {
            db.IntegrationConnections.Update(connection);
        }
        else
        {
            db.Entry(tracked).CurrentValues.SetValues(connection);
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteIntegrationConnectionAsync(Guid id, CancellationToken ct)
    {
        var conn = await db.IntegrationConnections.FirstOrDefaultAsync(i => i.Id == id, ct);
        if (conn is not null)
        {
            conn.Archive();
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<IntegrationEstablishmentView>> ListIntegrationEstablishmentsAsync(
        IReadOnlyCollection<Guid> integrationIds,
        CancellationToken ct
    )
    {
        return await (
            from map in db.EstablishmentIntegrations.AsNoTracking()
            join establishment in db.Establishments.AsNoTracking()
                on map.EstablishmentId equals establishment.Id
            where integrationIds.Contains(map.IntegrationConnectionId)
            orderby establishment.Name
            select new IntegrationEstablishmentView(
                map.IntegrationConnectionId,
                map.EstablishmentId,
                establishment.Name
            )
        ).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<EstablishmentOwnerView>> ListEstablishmentOwnersAsync(
        IReadOnlyCollection<Guid> establishmentIds,
        CancellationToken ct
    )
    {
        return await db
            .Establishments.AsNoTracking()
            .Where(x => establishmentIds.Contains(x.Id))
            .Select(x => new EstablishmentOwnerView(x.Id, x.OrganizationId))
            .ToListAsync(ct);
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
        var targets = establishmentIds.Distinct().ToArray();
        var existing = await db
            .EstablishmentIntegrations.Where(m => m.IntegrationConnectionId == integrationId)
            .ToListAsync(ct);
        db.EstablishmentIntegrations.RemoveRange(existing);

        if (targets.Length > 0)
        {
            var priorEstIntegrations = await db
                .EstablishmentIntegrations.Where(m =>
                    targets.Contains(m.EstablishmentId) && m.IntegrationConnectionId != integrationId
                )
                .ToListAsync(ct);
            db.EstablishmentIntegrations.RemoveRange(priorEstIntegrations);
        }

        // Flush deletions before inserts so PostgreSQL enforces UNIQUE(EstablishmentId) cleanly during reassignment.
        if (db.ChangeTracker.HasChanges())
        {
            await db.SaveChangesAsync(ct);
        }

        foreach (var estId in targets)
        {
            db.EstablishmentIntegrations.Add(new EstablishmentIntegration(estId, integrationId));
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
            when (ex.InnerException
                    is Npgsql.PostgresException
                    {
                        ConstraintName: "IX_establishment_integrations_EstablishmentId"
                    }
            )
        {
            throw new AdminConflictException(
                "Um dos gabinetes selecionados foi associado concorrentemente a outra ligação XD. Atualize e tente novamente."
            );
        }
    }

    // Transaction & Concurrency
    public async Task<T> ExecuteInTransactionAsync<T>(Func<Task<T>> operation, CancellationToken ct)
    {
        // Join a caller's transaction so a larger unit (organization + leader account) commits or fails as one.
        if (db.Database.CurrentTransaction is not null)
        {
            return await operation();
        }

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
        if (db.Database.CurrentTransaction is not null)
        {
            await operation();
            return;
        }

        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await operation();
            await tx.CommitAsync(ct);
        });
    }

    // Server statistics have no LINQ form: these two system functions stay as SQL.
    public async Task<(long DatabaseSizeBytes, int ActiveConnections)> GetPostgresOperationalMetricsAsync(
        CancellationToken ct
    )
    {
        var size = await db
            .Database.SqlQuery<long>(
                $"SELECT COALESCE(pg_database_size(current_database()), 0)::bigint AS \"Value\""
            )
            .SingleAsync(ct);
        var connections = await db
            .Database.SqlQuery<int>(
                $"SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database()"
            )
            .SingleAsync(ct);
        return (size, connections);
    }

    // The clinic tables live in the same database as the admin schema. Errors are not swallowed:
    // a broken query must show as an error, never as a quiet series of zeros.
    public async Task<IReadOnlyList<DailyMetricPointView>> GetRealDailyTelemetryPointsAsync(
        Guid? organizationId,
        int days,
        CancellationToken ct
    )
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var first = today.AddDays(1 - days);
        var since = new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var until = since.AddDays(days);
        Guid? org = organizationId is { } id && id != Guid.Empty ? id : null;

        async Task<Dictionary<DateOnly, int>> PerDayAsync(IQueryable<DateTimeOffset> moments)
        {
            return await moments
                .Where(at => at >= since && at < until)
                .GroupBy(at => DateOnly.FromDateTime(at.UtcDateTime))
                .Select(g => new { Day = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Day, x => x.Count, ct);
        }

        var appointments = await PerDayAsync(
            db.Set<AppointmentActivity>()
                .Where(x => org == null || x.OrganizationId == org)
                .Select(x => x.StartsAt)
        );
        var patients = await PerDayAsync(
            db.Set<PatientActivity>()
                .Where(x => org == null || x.OrganizationId == org)
                .Select(x => x.CreatedAt)
        );
        var cash = await PerDayAsync(
            db.Set<CashActivity>().Where(x => org == null || x.OrganizationId == org).Select(x => x.CreatedAt)
        );
        var messages = await PerDayAsync(
            db.Set<MessageActivity>()
                .Where(x => org == null || x.OrganizationId == org)
                .Select(x => x.CreatedAt)
        );
        var audits = await PerDayAsync(
            db.Set<AuditActivity>()
                .Where(x => org == null || x.Clinic.OrganizationId == org)
                .Select(x => x.At)
        );
        return Enumerable
            .Range(0, days)
            .Select(offset =>
            {
                var day = first.AddDays(offset);
                return new DailyMetricPointView(
                    day,
                    appointments.GetValueOrDefault(day),
                    patients.GetValueOrDefault(day),
                    cash.GetValueOrDefault(day),
                    messages.GetValueOrDefault(day),
                    audits.GetValueOrDefault(day)
                );
            })
            .ToList();
    }

    public async Task<IReadOnlyDictionary<Guid, OrganizationActivityView>> GetOrganizationActivityAsync(
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var utc = now.ToUniversalTime();
        var month = new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var nextMonth = month.AddMonths(1);
        var week = utc.AddDays(-7);
        var month30 = utc.AddDays(-30);
        var appointments = await db.Set<AppointmentActivity>()
            .Where(x => x.StartsAt >= month && x.StartsAt < nextMonth)
            .GroupBy(x => x.OrganizationId)
            .Select(g => new { Organization = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Organization, x => x.Count, ct);
        var messages = await db.Set<MessageActivity>()
            .Where(x =>
                MessageActivity.SentStatuses.Contains(x.Status) && (x.AcceptedAt ?? x.DeliveredAt) >= month
            )
            .GroupBy(x => x.OrganizationId)
            .Select(g => new
            {
                Organization = g.Key,
                Sms = g.Count(x => x.Channel == "sms"),
                Email = g.Count(x => x.Channel == "email"),
            })
            .ToDictionaryAsync(x => x.Organization, ct);
        var audits = await db.Set<AuditActivity>()
            .Where(x => x.At >= month30)
            .GroupBy(x => x.Clinic.OrganizationId)
            .Select(g => new
            {
                Organization = g.Key,
                Days = g.Select(x => DateOnly.FromDateTime(x.At.UtcDateTime)).Distinct().Count(),
                Week = g.Count(x => x.At >= week),
                Last = g.Max(x => (DateTimeOffset?)x.At),
            })
            .ToDictionaryAsync(x => x.Organization, ct);
        return appointments
            .Keys.Union(messages.Keys)
            .Union(audits.Keys)
            .ToDictionary(
                o => o,
                o => new OrganizationActivityView(
                    appointments.GetValueOrDefault(o),
                    messages.GetValueOrDefault(o)?.Sms ?? 0,
                    messages.GetValueOrDefault(o)?.Email ?? 0,
                    audits.GetValueOrDefault(o)?.Days ?? 0,
                    audits.GetValueOrDefault(o)?.Week ?? 0,
                    audits.GetValueOrDefault(o)?.Last
                )
            );
    }
}
