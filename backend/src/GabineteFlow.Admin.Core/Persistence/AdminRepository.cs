using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace GabineteFlow.Admin.Core.Persistence;

public sealed class AdminRepository(AdminDbContext db) : IAdminRepository
{
    public async Task<IReadOnlyList<UserAccessView>> ListUserAccessViewsAsync(
        Guid organizationId,
        Guid? establishmentId,
        CancellationToken ct
    ) =>
        await db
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

    public Task<OrganizationView?> GetOrganizationViewAsync(Guid organizationId, CancellationToken ct) =>
        db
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

    public Task<EstablishmentView?> GetEstablishmentViewAsync(
        Guid organizationId,
        Guid establishmentId,
        CancellationToken ct
    ) =>
        db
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

    public async Task<IReadOnlyList<AuthorizationOrganization>> ListAuthorizationOrganizationsAsync(
        CancellationToken ct
    ) =>
        await db
            .Organizations.AsNoTracking()
            .OrderBy(x => x.Id)
            .Take(2)
            .Select(x => new AuthorizationOrganization(x.Id, x.Status))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<AuthorizedEstablishment>> ListAuthorizedEstablishmentsAsync(
        string userId,
        Guid organizationId,
        CancellationToken ct
    ) =>
        await (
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

    public Task<AuthorizationSubscription?> GetAuthorizationSubscriptionAsync(
        Guid organizationId,
        CancellationToken ct
    ) =>
        db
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

    public async Task<IReadOnlyList<string>> ListAuthorizationModulesAsync(
        Guid subscriptionId,
        CancellationToken ct
    ) =>
        await db
            .SubscriptionModules.AsNoTracking()
            .Where(x =>
                x.SubscriptionId == subscriptionId
                && x.Active
                && x.Scope == ModuleScope.Organization
                && x.EstablishmentId == null
            )
            .Select(x => x.ModuleCode)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Establishment>> ListLeaderEstablishmentsAsync(
        string userId,
        CancellationToken ct
    ) =>
        await (
            from leader in db.OrganizationLeaders.AsNoTracking()
            join establishment in db.Establishments
                on leader.OrganizationId equals establishment.OrganizationId
            where leader.UserId == userId && leader.Active && establishment.Active
            select establishment
        ).ToListAsync(ct);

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
            return null;
        return await db.Organizations.FirstOrDefaultAsync(o => o.Id == id, ct);
    }

    public async Task AddOrganizationAsync(Organization org, CancellationToken ct)
    {
        // Serialize initial provisioning, including concurrent requests in separate Admin processes.
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Company provisioning requires a transaction.");
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(714290032)", ct);
        if (await db.Organizations.AnyAsync(ct))
            throw new GabineteFlow.Admin.Domain.Exceptions.AdminConflictException(
                "A empresa desta instalação já está configurada."
            );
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
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        db.Establishments.Add(est);

        // Synchronize operational Clinic table atomically
        var clinicExists = await db.OperationalClinics.AnyAsync(c => c.Id == est.Id, ct);
        if (!clinicExists)
        {
            db.OperationalClinics.Add(new OperationalClinic(est.Id, est.Name, est.TimeZone));
        }

        await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "ClinicOrganizations" ("ClinicId", "OrganizationId") VALUES ({est.Id}, {est.OrganizationId})
            ON CONFLICT ("ClinicId") DO NOTHING
            """,
            ct
        );
        var owner = await db
            .Database.SqlQuery<Guid>(
                $"""
                SELECT "OrganizationId" AS "Value" FROM "ClinicOrganizations" WHERE "ClinicId" = {est.Id}
                """
            )
            .SingleAsync(ct);
        if (owner != est.OrganizationId)
            throw new GabineteFlow.Admin.Domain.Exceptions.AdminConflictException(
                "O gabinete já pertence a outra organização operacional."
            );
        if (ownTransaction is not null)
            await ownTransaction.CommitAsync(ct);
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
        // Reconfiguration can return a replacement while the original is still tracked in this request.
        var tracked = db.IntegrationConnections.Local.FirstOrDefault(x => x.Id == connection.Id);
        if (tracked is null)
            db.IntegrationConnections.Update(connection);
        else
            db.Entry(tracked).CurrentValues.SetValues(connection);
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteIntegrationConnectionAsync(Guid id, CancellationToken ct)
    {
        var conn = await db.IntegrationConnections.FirstOrDefaultAsync(i => i.Id == id, ct);
        if (conn is not null)
            conn.Archive();

        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<IntegrationEstablishmentView>> ListIntegrationEstablishmentsAsync(
        IReadOnlyCollection<Guid> integrationIds,
        CancellationToken ct
    ) =>
        await (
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

    public async Task<IReadOnlyList<EstablishmentOwnerView>> ListEstablishmentOwnersAsync(
        IReadOnlyCollection<Guid> establishmentIds,
        CancellationToken ct
    ) =>
        await db
            .Establishments.AsNoTracking()
            .Where(x => establishmentIds.Contains(x.Id))
            .Select(x => new EstablishmentOwnerView(x.Id, x.OrganizationId))
            .ToListAsync(ct);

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
        // Join a caller's transaction so a larger unit (organization + leader account) commits or fails as one.
        if (db.Database.CurrentTransaction is not null)
            return await operation();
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

    public async Task<(long DatabaseSizeBytes, int ActiveConnections)> GetPostgresOperationalMetricsAsync(
        CancellationToken ct
    )
    {
        await using var cmd = await CommandAsync(
            """
            SELECT COALESCE(pg_database_size(current_database()), 0)::bigint,
                   (SELECT count(*)::int FROM pg_stat_activity WHERE datname = current_database());
            """,
            ct
        );
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return (reader.GetInt64(0), reader.GetInt32(1));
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
        const string sql = """
            WITH scope AS (SELECT "ClinicId", "OrganizationId" FROM "ClinicOrganizations"
                           WHERE @org IS NULL OR "OrganizationId" = @org),
            appts AS (SELECT ("StartsAt" AT TIME ZONE 'UTC')::date AS d, count(*)::int AS n FROM "Appointments"
                      WHERE "StartsAt" >= @since AND "StartsAt" < @until AND (@org IS NULL OR "OrganizationId" = @org) GROUP BY 1),
            patients AS (SELECT ("CreatedAt" AT TIME ZONE 'UTC')::date AS d, count(*)::int AS n FROM "Patients"
                         WHERE "CreatedAt" >= @since AND "CreatedAt" < @until AND (@org IS NULL OR "OrganizationId" = @org) GROUP BY 1),
            cash AS (SELECT ("CreatedAt" AT TIME ZONE 'UTC')::date AS d, count(*)::int AS n FROM "CashMovements"
                     WHERE "CreatedAt" >= @since AND "CreatedAt" < @until AND (@org IS NULL OR "OrganizationId" = @org) GROUP BY 1),
            outbox AS (SELECT ("CreatedAt" AT TIME ZONE 'UTC')::date AS d, count(*)::int AS n FROM communications.outbox_messages
                       WHERE "CreatedAt" >= @since AND "CreatedAt" < @until AND (@org IS NULL OR "OrganizationId" = @org) GROUP BY 1),
            audits AS (SELECT (a."At" AT TIME ZONE 'UTC')::date AS d, count(*)::int AS n FROM "AuditEntries" a
                       JOIN scope s ON s."ClinicId" = a."ClinicId"
                       WHERE a."At" >= @since AND a."At" < @until GROUP BY 1)
            SELECT day::date, COALESCE(appts.n, 0), COALESCE(patients.n, 0), COALESCE(cash.n, 0), COALESCE(outbox.n, 0), COALESCE(audits.n, 0)
            FROM generate_series(@first::date, @first::date + (@days - 1), interval '1 day') AS day
            LEFT JOIN appts ON appts.d = day::date
            LEFT JOIN patients ON patients.d = day::date
            LEFT JOIN cash ON cash.d = day::date
            LEFT JOIN outbox ON outbox.d = day::date
            LEFT JOIN audits ON audits.d = day::date
            ORDER BY 1;
            """;
        var points = new List<DailyMetricPointView>(days);
        await using var command = await CommandAsync(sql, ct);
        Add(
            command,
            "org",
            organizationId is { } id && id != Guid.Empty ? id : null,
            NpgsqlTypes.NpgsqlDbType.Uuid
        );
        Add(command, "since", since, NpgsqlTypes.NpgsqlDbType.TimestampTz);
        Add(command, "until", until, NpgsqlTypes.NpgsqlDbType.TimestampTz);
        Add(command, "first", first, NpgsqlTypes.NpgsqlDbType.Date);
        Add(command, "days", days, NpgsqlTypes.NpgsqlDbType.Integer);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            points.Add(
                new(
                    DateOnly.FromDateTime(reader.GetDateTime(0)),
                    reader.GetInt32(1),
                    reader.GetInt32(2),
                    reader.GetInt32(3),
                    reader.GetInt32(4),
                    reader.GetInt32(5)
                )
            );
        return points;
    }

    public async Task<IReadOnlyDictionary<Guid, OrganizationActivityView>> GetOrganizationActivityAsync(
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var utc = now.ToUniversalTime();
        var month = new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero);
        const string sql = """
            WITH appts AS (SELECT "OrganizationId" AS o, count(*)::int AS n FROM "Appointments"
                           WHERE "StartsAt" >= @month AND "StartsAt" < @nextMonth GROUP BY 1),
            messages AS (SELECT "OrganizationId" AS o,
                                count(*) FILTER (WHERE "Channel" = 'sms')::int AS sms,
                                count(*) FILTER (WHERE "Channel" = 'email')::int AS email
                         FROM communications.outbox_messages WHERE "Status" IN (2, 4) AND COALESCE("AcceptedAt", "DeliveredAt") >= @month GROUP BY 1),
            audits AS (SELECT c."OrganizationId" AS o,
                              count(DISTINCT (a."At" AT TIME ZONE 'UTC')::date)::int AS days,
                              count(*) FILTER (WHERE a."At" >= @week)::int AS week,
                              max(a."At") AS last
                       FROM "AuditEntries" a JOIN "ClinicOrganizations" c ON c."ClinicId" = a."ClinicId"
                       WHERE a."At" >= @month30 GROUP BY 1)
            SELECT o, COALESCE(max(n), 0), COALESCE(max(sms), 0), COALESCE(max(email), 0), COALESCE(max(days), 0), COALESCE(max(week), 0), max(last)
            FROM (SELECT o, n, NULL::int AS sms, NULL::int AS email, NULL::int AS days, NULL::int AS week, NULL::timestamptz AS last FROM appts
                  UNION ALL SELECT o, NULL, sms, email, NULL, NULL, NULL FROM messages
                  UNION ALL SELECT o, NULL, NULL, NULL, days, week, last FROM audits) per_source
            GROUP BY o;
            """;
        var result = new Dictionary<Guid, OrganizationActivityView>();
        await using var command = await CommandAsync(sql, ct);
        Add(command, "month", month, NpgsqlTypes.NpgsqlDbType.TimestampTz);
        Add(command, "nextMonth", month.AddMonths(1), NpgsqlTypes.NpgsqlDbType.TimestampTz);
        Add(command, "week", utc.AddDays(-7), NpgsqlTypes.NpgsqlDbType.TimestampTz);
        Add(command, "month30", utc.AddDays(-30), NpgsqlTypes.NpgsqlDbType.TimestampTz);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            result[reader.GetGuid(0)] = new(
                reader.GetInt32(1),
                reader.GetInt32(2),
                reader.GetInt32(3),
                reader.GetInt32(4),
                reader.GetInt32(5),
                reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6)
            );
        return result;
    }

    private async Task<System.Data.Common.DbCommand> CommandAsync(string sql, CancellationToken ct)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
            await db.Database.OpenConnectionAsync(ct);
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        return command;
    }

    private static void Add(
        System.Data.Common.DbCommand command,
        string name,
        object? value,
        NpgsqlTypes.NpgsqlDbType type
    ) => command.Parameters.Add(new Npgsql.NpgsqlParameter(name, type) { Value = value ?? DBNull.Value });
}
