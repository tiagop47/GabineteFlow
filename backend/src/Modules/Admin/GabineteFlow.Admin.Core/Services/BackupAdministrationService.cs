using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Admin.Core.Services;

public sealed record BackupOverview(
    BackupPolicy Policy,
    IReadOnlyList<BackupDestination> Destinations,
    IReadOnlyList<BackupRun> Runs,
    DateTimeOffset? LastOffsiteSuccess,
    bool AgentOnline,
    DateTimeOffset? RestoreTestFailureAt
);

public sealed record SaveBackupPolicy(
    bool Enabled,
    TimeOnly DailyAt,
    string TimeZone,
    int LocalRetentionDays,
    int RemoteRetentionDays,
    int RestoreTestIntervalDays,
    string? EncryptionRecipients,
    int Version
);

public sealed record SaveBackupDestination(
    string Name,
    string Host,
    int Port,
    string Username,
    string RemoteDirectory,
    string? HostKey
);

/// <summary>Admin panel side of backups. The panel and the server agent share only the database:
/// configuration and requests go in, the agent writes results back.</summary>
public sealed class BackupAdministrationService(AdminDbContext db, TimeProvider clock)
{
    public static readonly TimeSpan AgentHeartbeat = TimeSpan.FromMinutes(3);

    public async Task<BackupOverview> GetAsync(CancellationToken ct)
    {
        var policy =
            await db.BackupPolicies.AsNoTracking().SingleOrDefaultAsync(ct)
            ?? new BackupPolicy(clock.GetUtcNow());
        var destinations = await db
            .BackupDestinations.AsNoTracking()
            .OrderByDescending(x => x.Active)
            .ThenBy(x => x.Name)
            .ToListAsync(ct);
        var runs = await db
            .BackupRuns.AsNoTracking()
            .OrderByDescending(x => x.RequestedAt)
            .Take(30)
            .ToListAsync(ct);
        var lastOffsite = await db
            .BackupDestinations.AsNoTracking()
            .Where(x => x.Active)
            .MaxAsync(x => x.LastUploadAt, ct);
        var online = policy.AgentSeenAt is { } seen && clock.GetUtcNow() - seen < AgentHeartbeat;
        // The overview keeps only the last 30 runs: the restore verdict must come from the newest
        // run that actually tested, wherever it is in the history. Runs without a test (null)
        // neither raise nor clear the alert.
        var lastRestore = await db
            .BackupRuns.AsNoTracking()
            .Where(x => x.RestoreVerified != null)
            .OrderByDescending(x => x.FinishedAt ?? x.RequestedAt)
            .Select(x => new { Verified = x.RestoreVerified == true, At = x.FinishedAt ?? x.RequestedAt })
            .FirstOrDefaultAsync(ct);
        var restoreFailure = lastRestore is { Verified: false } ? lastRestore.At : (DateTimeOffset?)null;
        return new BackupOverview(policy, destinations, runs, lastOffsite, online, restoreFailure);
    }

    public async Task SavePolicyAsync(string actor, SaveBackupPolicy request, CancellationToken ct)
    {
        var policy = await db.BackupPolicies.SingleOrDefaultAsync(ct);
        if (policy is null)
        {
            db.BackupPolicies.Add(policy = new BackupPolicy(clock.GetUtcNow()));
        }
        else if (policy.Version != request.Version)
        {
            throw new AdminDomainException(
                "A política foi alterada entretanto. Recarregue a página e repita."
            );
        }

        policy.Update(
            request.Enabled,
            request.DailyAt,
            request.TimeZone,
            request.LocalRetentionDays,
            request.RemoteRetentionDays,
            request.RestoreTestIntervalDays,
            request.EncryptionRecipients,
            actor,
            clock.GetUtcNow()
        );
        Audit(
            actor,
            "Backup.PolicyUpdated",
            "BackupPolicy",
            policy.Id,
            $"Enabled={policy.Enabled};DailyAt={policy.DailyAt:HH\\:mm};Recipients={policy.Recipients.Count}"
        );
        await SaveAsync(ct);
    }

    public async Task<Guid> AddDestinationAsync(
        string actor,
        SaveBackupDestination request,
        CancellationToken ct
    )
    {
        var destination = new BackupDestination(
            Guid.NewGuid(),
            request.Name,
            request.Host,
            request.Port,
            request.Username,
            request.RemoteDirectory,
            request.HostKey,
            clock.GetUtcNow()
        );
        destination.RequestTest(clock.GetUtcNow());
        db.BackupDestinations.Add(destination);
        Audit(actor, "Backup.DestinationCreated", "BackupDestination", destination.Id, Describe(destination));
        await SaveAsync(ct);
        return destination.Id;
    }

    public async Task UpdateDestinationAsync(
        string actor,
        Guid id,
        SaveBackupDestination request,
        CancellationToken ct
    )
    {
        var destination = await Destination(id, ct);
        destination.Change(
            request.Name,
            request.Host,
            request.Port,
            request.Username,
            request.RemoteDirectory,
            request.HostKey
        );
        if (destination.Active)
        {
            destination.RequestTest(clock.GetUtcNow());
        }

        Audit(actor, "Backup.DestinationUpdated", "BackupDestination", id, Describe(destination));
        await SaveAsync(ct);
    }

    public async Task SetDestinationActiveAsync(string actor, Guid id, bool active, CancellationToken ct)
    {
        var destination = await Destination(id, ct);
        if (active)
        {
            destination.Activate();
        }
        else
        {
            destination.Deactivate();
        }

        Audit(
            actor,
            active ? "Backup.DestinationActivated" : "Backup.DestinationDeactivated",
            "BackupDestination",
            id,
            null
        );
        await SaveAsync(ct);
    }

    public async Task RequestTestAsync(Guid id, CancellationToken ct)
    {
        (await Destination(id, ct)).RequestTest(clock.GetUtcNow());
        await SaveAsync(ct);
    }

    public async Task TrustObservedHostKeyAsync(string actor, Guid id, CancellationToken ct)
    {
        var destination = await Destination(id, ct);
        destination.TrustObservedHostKey();
        destination.RequestTest(clock.GetUtcNow());
        Audit(
            actor,
            "Backup.HostKeyTrusted",
            "BackupDestination",
            id,
            BackupDestination.Fingerprint(destination.HostKey)
        );
        await SaveAsync(ct);
    }

    public async Task<Guid> RequestRunAsync(string actor, CancellationToken ct)
    {
        // A request made while a backup is running is queued; only one pending request at a time.
        if (await db.BackupRuns.AnyAsync(x => x.Status == BackupRunStatus.Requested, ct))
        {
            throw new AdminDomainException("Já existe um backup pedido, à espera do servidor.");
        }

        var run = BackupRun.Request(actor, clock.GetUtcNow());
        db.BackupRuns.Add(run);
        Audit(actor, "Backup.RunRequested", "BackupRun", run.Id, null);
        await SaveAsync(ct);
        return run.Id;
    }

    private async Task<BackupDestination> Destination(Guid id, CancellationToken ct)
    {
        return await db.BackupDestinations.SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new AdminDomainException("Destino de backup não encontrado.");
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new AdminDomainException(
                "O registo foi alterado entretanto. Recarregue a página e repita."
            );
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw new AdminDomainException("Já existe um backup pedido, à espera do servidor.");
        }
    }

    private void Audit(string actor, string action, string type, Guid id, string? details)
    {
        db.CommercialAuditEntries.Add(
            new CommercialAuditEntry(
                Guid.NewGuid(),
                actor.Length > 100 ? actor[..100] : actor,
                action,
                type,
                id,
                details,
                clock.GetUtcNow()
            )
        );
    }

    private static string Describe(BackupDestination d)
    {
        return $"{d.Username}@{d.Host}:{d.Port}{d.RemoteDirectory};HostKey={BackupDestination.Fingerprint(d.HostKey) ?? "por confirmar"}";
    }
}
