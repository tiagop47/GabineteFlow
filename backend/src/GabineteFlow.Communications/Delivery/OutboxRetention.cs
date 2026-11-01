using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Communications;

/// <summary>Removes finished outbox messages after Retention:OutboxDays (180 by default), in batches, every
/// Retention:IntervalHours. Messages with an unknown outcome stay until reconciled. Runs through the application
/// DbContext outside any request, i.e. in the host's system scope.</summary>
internal sealed class OutboxRetention(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<OutboxRetention> logger
) : BackgroundService
{
    private const int Batch = 5000;

    public int OutboxDays => Days("Retention:OutboxDays", 180);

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
                    if (removed > 0)
                        logger.LogInformation("Retenção: {Outbox} mensagens antigas removidas.", removed);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(
                        ex,
                        "Retenção de mensagens falhou; nova tentativa em {Interval}.",
                        interval
                    );
                }
                await Task.Delay(interval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ICommunicationsDatabase>().Context;
        var cutoff = clock.GetUtcNow().AddDays(-OutboxDays);
        var total = 0;
        int removed;
        do
        {
            // Accepted, Delivered, Failed and Cancelled; never Pending, Processing or Unknown.
            removed = await db.Database.ExecuteSqlRawAsync(
                """
                DELETE FROM communications.outbox_messages WHERE "Id" IN
                  (SELECT "Id" FROM communications.outbox_messages WHERE "CreatedAt" < {0} AND "Status" IN (2, 3, 4, 6)
                   AND ("MessageType" <> 'birthday' OR "CreatedAt" < {1}) LIMIT 5000)
                """,
                [cutoff, clock.GetUtcNow().AddDays(-370)],
                ct
            );
            total += removed;
        } while (removed == Batch);
        // Daily limit counters only matter for their own day; a month is kept for analysis.
        var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddDays(-35);
        await db.Database.ExecuteSqlRawAsync(
            """
            DELETE FROM communications.send_quota_usage WHERE "Day" < {0};
            DELETE FROM communications.send_quotas WHERE "Day" < {0};
            """,
            [day],
            ct
        );
        await db.Database.ExecuteSqlRawAsync(
            "DELETE FROM communications.webhook_receipts WHERE \"ReceivedAt\" < {0}",
            [clock.GetUtcNow().AddDays(-2)],
            ct
        );
        return total;
    }

    private int Days(string key, int fallback) =>
        int.TryParse(configuration[key], out var value) && value >= 0 ? value : fallback;
}
