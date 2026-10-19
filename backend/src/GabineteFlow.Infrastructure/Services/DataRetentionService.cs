using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Infrastructure.Services;

/// <summary>Removes technical rows that only matter for a while, so tables and backups do not grow forever:
/// idempotency keys (a retry happens within seconds) and finished outbox messages (unknown outcomes stay until
/// reconciled). Audit entries are kept:
/// they are the record of who did what with clinical data (Retention:AuditDays enables a limit if required).</summary>
public sealed class DataRetentionService(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<DataRetentionService> logger
) : BackgroundService
{
    private const int Batch = 5000;

    public int IdempotencyDays => Days("Retention:IdempotencyDays", 30);
    public int OutboxDays => Days("Retention:OutboxDays", 180);

    /// <summary>0 = keep audit entries forever (default).</summary>
    public int AuditDays => Days("Retention:AuditDays", 0);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Retention:Enabled", true))
            return;
        var interval = TimeSpan.FromHours(Days("Retention:IntervalHours", 6));
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var removed = await RunOnceAsync(stoppingToken);
                    if (removed.Total > 0)
                        logger.LogInformation(
                            "Retenção: {Idempotency} chaves de idempotência, {Outbox} mensagens e {Audit} auditorias removidas.",
                            removed.Idempotency,
                            removed.Outbox,
                            removed.Audit
                        );
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // The loop must survive a database outage; the failure is logged, never hidden.
                    logger.LogError(ex, "Retenção de dados falhou; nova tentativa em {Interval}.", interval);
                }
                await Task.Delay(interval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    public async Task<(int Idempotency, int Outbox, int Audit, int Total)> RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var now = clock.GetUtcNow();
        var idempotency = await DeleteAsync(
            db,
            """
            DELETE FROM "IdempotencyRecords" WHERE "Id" IN
              (SELECT "Id" FROM "IdempotencyRecords" WHERE "CreatedAt" < {0} LIMIT 5000)
            """,
            now.AddDays(-IdempotencyDays),
            ct
        );
        var outbox = await DeleteAsync(
            db,
            """
            DELETE FROM outbox_messages WHERE "Id" IN
              (SELECT "Id" FROM outbox_messages WHERE "CreatedAt" < {0} AND "Status" IN (2, 3, 4, 6) LIMIT 5000)
            """,
            now.AddDays(-OutboxDays),
            ct
        );
        var audit =
            AuditDays <= 0
                ? 0
                : await DeleteAsync(
                    db,
                    """
                    DELETE FROM "AuditEntries" WHERE "Id" IN
                      (SELECT "Id" FROM "AuditEntries" WHERE "At" < {0} LIMIT 5000)
                    """,
                    now.AddDays(-AuditDays),
                    ct
                );
        return (idempotency, outbox, audit, idempotency + outbox + audit);
    }

    // Small batches keep locks and WAL bursts short on a busy database.
    private static async Task<int> DeleteAsync(
        ApplicationDbContext db,
        string sql,
        DateTimeOffset cutoff,
        CancellationToken ct
    )
    {
        var total = 0;
        int removed;
        do
        {
            removed = await db.Database.ExecuteSqlRawAsync(sql, [cutoff], ct);
            total += removed;
        } while (removed == Batch);
        return total;
    }

    private int Days(string key, int fallback) =>
        int.TryParse(configuration[key], out var value) && value >= 0 ? value : fallback;
}
