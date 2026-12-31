using GabineteFlow.Domain.Enums;
using GabineteFlow.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Infrastructure.Services;

/// <summary>
///     Removes technical rows that only matter for a while, so tables and backups do not grow forever:
///     idempotency keys (a retry happens within seconds). Outbox messages are the communications module's
///     (OutboxRetention). Audit entries are kept:
///     they are the record of who did what with clinical data (Retention:AuditDays enables a limit if required).
/// </summary>
public sealed partial class DataRetentionService(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<DataRetentionService> logger
) : BackgroundService
{
    private const int Batch = 5000;

    public int IdempotencyDays => Days("Retention:IdempotencyDays", 30);

    /// <summary>0 = keep audit entries forever (default).</summary>
    public int AuditDays => Days("Retention:AuditDays", 0);

    /// <summary>Days after a cancelled/no-show appointment ends before its clinical pre-intake is purged.</summary>
    public int PreIntakeDays => Days("Retention:PreIntakeDays", 30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (bool.TryParse(configuration["Retention:Enabled"], out var enabled) && !enabled)
        {
            return;
        }

        var configuredHours = configuration["Retention:IntervalHours"];
        // Timer durations are limited to just under 50 days.
        if (!int.TryParse(configuredHours, out var hours) || hours is < 1 or > 1193)
        {
            hours = 6;
            if (configuredHours is not null)
            {
                logger.LogWarning("Retention:IntervalHours invalid; using {Hours} hours.", hours);
            }
        }

        var interval = TimeSpan.FromHours(hours);
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), clock, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var removed = await RunOnceAsync(stoppingToken);
                    if (removed.Total > 0)
                    {
                        LogRetentionApplied(logger, removed.Idempotency, removed.Audit);
                    }
                }
                catch (Exception ex)
                    when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    // Database error messages may include the values of the rows involved.
                    var (errorType, errorCode) = PlatformErrorSanitizer.Describe(ex);
                    logger.LogError(
                        "Retenção de dados falhou ({ErrorType}, {ErrorCode}); nova tentativa em {Interval}.",
                        errorType,
                        errorCode,
                        interval
                    );
                }

                await Task.Delay(interval, clock, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    public async Task<(int Idempotency, int Audit, int Total)> RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var now = clock.GetUtcNow();
        await DeleteAsync(
            () => db.PatientPortalLinks.Where(x => x.ExpiresAt <= now).OrderBy(x => x.ExpiresAt),
            ct
        );
        var idempotencyCutoff = now.AddDays(-IdempotencyDays);
        var idempotency = await DeleteAsync(
            () => db.IdempotencyRecords.Where(x => x.CreatedAt < idempotencyCutoff).OrderBy(x => x.CreatedAt),
            ct
        );
        idempotency += await DeleteAsync(
            () =>
                db
                    .PublicBookingSubmissions.Where(x => x.CreatedAt < idempotencyCutoff)
                    .OrderBy(x => x.CreatedAt),
            ct
        );
        var auditCutoff = now.AddDays(-AuditDays);
        var audit =
            AuditDays <= 0
                ? 0
                : await DeleteAsync(
                    () => db.AuditEntries.Where(x => x.At < auditCutoff).OrderBy(x => x.At),
                    ct
                );
        var purged = await PurgePreIntakesAsync(db, now, ct);
        return (idempotency, audit + purged, idempotency + audit + purged);
    }

    // Clinical pre-intake on dead appointments: purge content in place, in batches, idempotently.
    private async Task<int> PurgePreIntakesAsync(
        ApplicationDbContext db,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var cutoff = now.AddDays(-PreIntakeDays);
        var total = 0;
        while (true)
        {
            var batch = await db
                .AppointmentPreIntakes.Where(x =>
                    x.Status == PreIntakeStatus.Submitted
                    && db.Appointments.Any(a =>
                        a.ClinicId == x.ClinicId
                        && a.Id == x.AppointmentId
                        && a.EndsAt <= cutoff
                        && (a.Status == AppointmentStatus.Cancelled || a.Status == AppointmentStatus.NoShow)
                    )
                )
                .OrderBy(x => x.Id)
                .Take(Batch)
                .ToListAsync(ct);
            if (batch.Count == 0)
            {
                break;
            }

            foreach (var preIntake in batch)
            {
                preIntake.Purge(now);
            }

            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            total += batch.Count;
            if (batch.Count < Batch)
            {
                break;
            }
        }

        return total;
    }

    // Small batches keep locks and WAL bursts short on a busy database.
    private static async Task<int> DeleteAsync<T>(Func<IQueryable<T>> expired, CancellationToken ct)
    {
        var total = 0;
        int removed;
        do
        {
            removed = await expired().Take(Batch).ExecuteDeleteAsync(ct);
            total += removed;
        } while (removed == Batch);

        return total;
    }

    private int Days(string key, int fallback)
    {
        return int.TryParse(configuration[key], out var value) && value >= 0 ? value : fallback;
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Retenção: {Idempotency} chaves de idempotência e {Audit} auditorias removidas."
    )]
    private static partial void LogRetentionApplied(ILogger logger, int idempotency, int audit);
}
