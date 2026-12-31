using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Communications;

/// <summary>Removes finished outbox messages after Retention:OutboxDays (180 by default), in batches, every
/// Retention:IntervalHours. Messages with an unknown outcome stay until reconciled; those closed by an operator only
/// lose their personal data. Runs through the application DbContext outside any request, i.e. in the host's system
/// scope.</summary>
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
                    if (removed > 0 && logger.IsEnabled(LogLevel.Information))
                    {
                        logger.LogInformation("Retenção: {Outbox} mensagens antigas removidas.", removed);
                    }
                }
                catch (Exception ex)
                    when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    // Type and code only: database errors may quote the values of the rows involved.
                    var (errorType, errorCode) = OutboxProcessor.DescribeFailure(ex);
                    logger.LogError(
                        "Retenção de mensagens falhou ({ErrorType}, {ErrorCode}); nova tentativa em {Interval}.",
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

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ICommunicationsDatabase>().Context;
        var now = clock.GetUtcNow();
        var cutoff = now.AddDays(-OutboxDays);
        var birthdayCutoff = now.AddDays(-370);
        var reservationCutoff = now.AddDays(-Math.Max(OutboxDays, 370));
        var total = await RemoveFinishedMessagesAsync(db, cutoff, birthdayCutoff, ct);
        int removed;
        // Daily limit counters only matter for their own day; a month is kept for analysis.
        var day = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-35);
        await db.Set<SendQuotaUsage>().Where(x => x.Day < day).ExecuteDeleteAsync(ct);
        await db.Set<SendQuota>().Where(x => x.Day < day).ExecuteDeleteAsync(ct);
        var webhookCutoff = now.AddDays(-2);
        await db.Set<WebhookReceipt>().Where(x => x.ReceivedAt < webhookCutoff).ExecuteDeleteAsync(ct);
        do
        {
            // Event keys are HMACs: without a reversible mapping, keep reservations conservatively when an
            // older message in the same company/channel can still be processed or reconciled. Birthdays
            // need the same minimum deduplication window as their outbox records.
            removed = await db.Set<CommunicationReservation>()
                .Where(r =>
                    r.ReservedAt < reservationCutoff
                    && r.BlockedUntil < now
                    && !db.Set<OutboxMessage>()
                        .Any(m =>
                            m.OrganizationId == r.OrganizationId
                            && m.Channel == r.Channel
                            && (
                                m.Status == OutboxMessageStatus.Pending
                                || m.Status == OutboxMessageStatus.Processing
                                || (m.Status == OutboxMessageStatus.Unknown && m.OperatorClosedAt == null)
                            )
                            && m.CreatedAt <= r.ReservedAt
                        )
                )
                .OrderBy(r => r.ReservedAt)
                .ThenBy(r => r.Id)
                .Take(Batch)
                .ExecuteDeleteAsync(ct);
        } while (removed == Batch);

        return total;
    }

    private static async Task<int> RemoveFinishedMessagesAsync(
        DbContext db,
        DateTimeOffset cutoff,
        DateTimeOffset birthdayCutoff,
        CancellationToken ct
    )
    {
        var total = 0;
        var pendingRefunds = SmsCreditService.PendingRefunds(db);
        var pendingSettlements = SmsCreditService.PendingSettlements(db);
        // Kept as evidence (wallet refund, settlement, operator decision), but personal data still
        // follows the privacy deadline; settlement needs only the ledger and the persisted charge.
        await RedactExpiredAsync(pendingRefunds, cutoff, birthdayCutoff, ct);
        await RedactExpiredAsync(pendingSettlements, cutoff, birthdayCutoff, ct);
        var operatorClosed = db.Set<OutboxMessage>().Where(m => m.OperatorClosedAt != null);
        await RedactExpiredAsync(operatorClosed, cutoff, birthdayCutoff, ct);
        int removed;
        do
        {
            // Accepted, Delivered, Failed and Cancelled; never Pending, Processing or Unknown.
            removed = await db.Set<OutboxMessage>()
                .Where(m =>
                    m.CreatedAt < cutoff
                    && (
                        m.Status == OutboxMessageStatus.Delivered
                        || m.Status == OutboxMessageStatus.Failed
                        || m.Status == OutboxMessageStatus.Accepted
                        || m.Status == OutboxMessageStatus.Cancelled
                    )
                    && (m.MessageType != BirthdaySchedule.MessageType || m.CreatedAt < birthdayCutoff)
                    && !pendingRefunds.Any(refund =>
                        refund.Id == m.Id && refund.OrganizationId == m.OrganizationId
                    )
                    && !pendingSettlements.Any(settlement =>
                        settlement.Id == m.Id && settlement.OrganizationId == m.OrganizationId
                    )
                )
                .OrderBy(m => m.CreatedAt)
                .ThenBy(m => m.Id)
                .Take(Batch)
                .ExecuteDeleteAsync(ct);
            total += removed;
        } while (removed == Batch);

        return total;
    }

    private static Task<int> RedactExpiredAsync(
        IQueryable<OutboxMessage> retained,
        DateTimeOffset cutoff,
        DateTimeOffset birthdayCutoff,
        CancellationToken ct
    )
    {
        return retained
            .Where(x =>
                x.CreatedAt < cutoff
                && (x.MessageType != BirthdaySchedule.MessageType || x.CreatedAt < birthdayCutoff)
                && x.Recipient != ErasedRecipient.Prefix
            )
            .ExecuteUpdateAsync(
                set =>
                    set.SetProperty(x => x.Recipient, ErasedRecipient.Prefix)
                        .SetProperty(x => x.RecipientName, (string?)null)
                        .SetProperty(x => x.Subject, (string?)null)
                        .SetProperty(x => x.Content, "")
                        .SetProperty(x => x.LastError, (string?)null),
                ct
            );
    }

    private int Days(string key, int fallback)
    {
        return int.TryParse(configuration[key], out var value) && value >= 0 ? value : fallback;
    }
}
