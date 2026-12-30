using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Communications;

/// <summary>Sends due outbox messages, one attempt each:
/// rules re-checked at send time → allowed recipient → provider not blocked → daily limits → SMS credits reserved
/// → persistent recipient cooldown → one provider call.
/// Accepted keeps the credits; rejected or not attempted returns them; unknown keeps them until the provider is
/// asked (GetPartnerEvents) — never resent automatically (uSendit API spec, section 7).
/// Does nothing while <see cref="IDeliveryGate.SendingEnabled"/> is false; hosted only when a delivery mode is configured.</summary>
internal sealed partial class OutboxProcessor(
    IServiceScopeFactory scopeFactory,
    IDeliveryGate gate,
    TimeProvider clock,
    IConfiguration configuration,
    ILogger<OutboxProcessor> logger,
    SmsBalanceMonitor? balanceMonitor = null
) : BackgroundService
{
    private const int BatchSize = 10;

    private const string RetryDeadlinePassed =
        "Não enviado: não resta tempo para nova tentativa no horário de envio; contacte o paciente.";

    private static readonly TimeSpan StaleProcessing = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan ReconcileEvery = TimeSpan.FromMinutes(5);

    internal sealed record Claimed(
        Guid Id,
        Guid OrganizationId,
        DateTimeOffset NextAttemptAt,
        string Channel
    );

    private readonly OutboxWalletRefundReconciler walletRefunds = new(scopeFactory, logger, BatchSize);
    private OutboxSendFence? sendFence;

    private OutboxSendFence SendFence => sendFence ??= new OutboxSendFence(clock, Postpone);

    internal static IQueryable<ExternalCustomerReference> OrderAuthoritativeLinks(
        IQueryable<ExternalCustomerReference> links,
        Guid clinicId,
        Guid patientId,
        Guid? birthdayConnectionId
    )
    {
        return OutboxDispatchResolver.OrderAuthoritativeLinks(
            links,
            clinicId,
            patientId,
            birthdayConnectionId
        );
    }

    public Task ReconcileWalletRefundsAsync(CancellationToken ct)
    {
        return walletRefunds.ReconcileAsync(ct);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var configuredSeconds = configuration["Communications:PollIntervalSeconds"];
        if (!int.TryParse(configuredSeconds, out var seconds) || seconds is < 1 or > 4294967)
        {
            seconds = 5;
            if (configuredSeconds is not null)
            {
                logger.LogWarning(
                    "Communications:PollIntervalSeconds invalid; using {Seconds} seconds.",
                    seconds
                );
            }
        }

        var pollInterval = TimeSpan.FromSeconds(seconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ReconcileWalletRefundsAsync(stoppingToken);
                var processed =
                    await ProcessBatchAsync(stoppingToken)
                    + await ReconcileAsync(stoppingToken, reconcileWallet: false);
                if (processed > 0)
                {
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // The loop survives a database outage; the error is logged, never hidden.
                var (errorType, errorCode) = DescribeFailure(ex);
                logger.LogError(
                    "Outbox: ciclo de envio falhou ({ErrorType}, {ErrorCode}).",
                    errorType,
                    errorCode
                );
            }

            try
            {
                await Task.Delay(pollInterval, clock, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    public async Task<int> ProcessBatchAsync(CancellationToken ct)
    {
        if (DeliveryConfiguration.DeliveryPaused(configuration))
        {
            return 0;
        }

        if (!gate.SendingEnabled && configuration is not SmsAccountConfiguration { StoredAccounts: true })
        {
            return 0;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<ICommunicationsDatabase>().Context;
        await OutboxClaimRecovery.RecoverInterruptedClaimsAsync(
            db,
            clock.GetUtcNow() - StaleProcessing,
            BatchSize,
            ct
        );

        using var activity = CommunicationsTelemetry.ActivitySource.StartActivity("outbox.process_batch");
        // Claim one row at a time so slow items (e.g. external XD birthday reads) or shutdowns never strand
        // unclaimed batch neighbours in Processing until StaleProcessing expires.
        var processed = 0;
        var acceptedSms = new HashSet<Guid>();
        try
        {
            for (var i = 0; i < BatchSize && !ct.IsCancellationRequested; i++)
            {
                var claimed = await ClaimNextAsync(db, ct);
                if (claimed is null)
                {
                    break;
                }

                await DispatchClaimAsync(services, claimed, acceptedSms, ct);
                processed++;
            }

            activity?.SetTag("outbox.processed", processed);
        }
        finally
        {
            foreach (var organization in acceptedSms)
            {
                balanceMonitor?.Schedule(organization);
            }
        }

        return processed;
    }

    private async Task<Claimed?> ClaimNextAsync(DbContext db, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var claimNow = clock.GetUtcNow();
        var claimed = await db
            .Database.SqlQuery<Claimed>(
                $"""
                 UPDATE communications.outbox_messages SET "Status" = {(int)
                     OutboxMessageStatus.Processing}, "NextAttemptAt" = {claimNow}, "SubmissionStarted" = FALSE
                 WHERE "Id" IN (
                     SELECT "Id" FROM communications.outbox_messages
                     WHERE "Status" = {(int)OutboxMessageStatus.Pending} AND "NextAttemptAt" <= {claimNow}
                     ORDER BY "NextAttemptAt" LIMIT 1
                     FOR UPDATE SKIP LOCKED)
                 RETURNING "Id", "OrganizationId", "NextAttemptAt", "Channel"
                 """
            )
            .ToListAsync(ct);
        var item = claimed.SingleOrDefault();
        if (item is { Channel: "sms" })
        {
            await SmsAccountChangeGuard.LockAsync(db, item.OrganizationId, ct);
        }

        await transaction.CommitAsync(ct);
        return item;
    }

    private async Task DispatchClaimAsync(
        IServiceProvider services,
        Claimed item,
        HashSet<Guid> acceptedSms,
        CancellationToken ct
    )
    {
        try
        {
            await DispatchAsync(services, item, acceptedSms, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Stale recovery reconciles an unfinished claim without retrying a possible send.
            var (errorType, errorCode) = DescribeFailure(ex);
            logger.LogError(
                "Outbox: processamento da mensagem {Id} falhou ({ErrorType}, {ErrorCode}).",
                item.Id,
                errorType,
                errorCode
            );
        }
    }

    public async Task<int> ReconcileAsync(CancellationToken ct, bool reconcileWallet = true)
    {
        if (DeliveryConfiguration.DeliveryPaused(configuration))
        {
            return 0;
        }

        if (!gate.SendingEnabled && configuration is not SmsAccountConfiguration { StoredAccounts: true })
        {
            return 0;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<ICommunicationsDatabase>().Context;
        var now = clock.GetUtcNow();
        // The dispatch loop already ran ReconcileWalletRefundsAsync this tick; standalone callers still get it.
        if (reconcileWallet)
        {
            await walletRefunds.ReconcileAsync(services, db, ct);
        }
        // Claim atomically: bump NextAttemptAt under FOR UPDATE SKIP LOCKED so concurrent instances do not
        // query GetPartnerEvents or race Refund/Accepted on the same Unknown message.
        var due = await db
            .Database.SqlQuery<Claimed>(
                $"""
                UPDATE communications.outbox_messages SET "NextAttemptAt" = {now}
                WHERE "Id" IN (
                    SELECT "Id" FROM communications.outbox_messages
                    WHERE "Status" = {(int)OutboxMessageStatus.Unknown}
                      AND "Channel" = 'sms' AND "OperatorClosedAt" IS NULL
                      AND "NextAttemptAt" <= {now - ReconcileEvery}
                    ORDER BY "NextAttemptAt" LIMIT {BatchSize}
                    FOR UPDATE SKIP LOCKED)
                RETURNING "Id", "OrganizationId", "NextAttemptAt", "Channel"
                """
            )
            .ToListAsync(ct);
        var handled = 0;
        foreach (var item in due)
        {
            try
            {
                await ReconcileOneAsync(services, db, item, ct);
                handled++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // One failing message never holds back the others. It stays Unknown (never resent) and goes to
                // the back of the queue. The type only: provider and database errors may quote the message.
                logger.LogError(
                    "Outbox: reconciliação da mensagem {Id} falhou ({ErrorType}); nova tentativa no próximo ciclo.",
                    item.Id,
                    ex.GetType().Name
                );
                await RequeueReconciliationAsync(db, item, ct);
            }
        }

        return handled;
    }

    private async Task ReconcileOneAsync(
        IServiceProvider services,
        DbContext db,
        Claimed item,
        CancellationToken ct
    )
    {
        // Keep the original account stable until the bounded lookup and its result have committed.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await SmsAccountChangeGuard.LockAsync(db, item.OrganizationId, ct);
        db.ChangeTracker.Clear();
        var message = await db.Set<OutboxMessage>()
            .SingleOrDefaultAsync(
                x =>
                    x.Id == item.Id
                    && x.OrganizationId == item.OrganizationId
                    && x.Status == OutboxMessageStatus.Unknown
                    && x.OperatorClosedAt == null
                    && x.NextAttemptAt == item.NextAttemptAt,
                ct
            );
        if (message is null)
        {
            return;
        }

        using var lookupTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lookupTimeout.CancelAfter(TimeSpan.FromSeconds(30));
        var accountSettings = services.GetService<ISmsAccountSource>() is { } accountSource
            ? await accountSource
                .LoadAsync(item.OrganizationId, lookupTimeout.Token)
                .WaitAsync(lookupTimeout.Token)
            : null;
        using var account = (configuration as SmsAccountConfiguration)?.Begin(accountSettings);
        var result = gate.ChannelReady("sms")
            ? await services
                .GetRequiredService<ISmsGateway>()
                .ReconcileAsync(message.Id, lookupTimeout.Token)
                .WaitAsync(lookupTimeout.Token)
            : new GatewayResult(DeliveryOutcome.Unknown);
        RecordReconciliationResult(message, result, clock.GetUtcNow());
        // Persist first with fencing check: credits must never move for a row this worker no longer owns.
        var affected = await PersistAsync(
            db,
            message,
            OutboxMessageStatus.Unknown,
            CancellationToken.None,
            item.NextAttemptAt
        );
        await transaction.CommitAsync(CancellationToken.None);
        if (affected != 1)
        {
            return;
        }

        await ReconcileCreditsAsync(services.GetRequiredService<ISmsCredits>(), message, result);
    }

    private static void RecordReconciliationResult(
        OutboxMessage message,
        GatewayResult result,
        DateTimeOffset now
    )
    {
        switch (result.Outcome)
        {
            case DeliveryOutcome.Accepted:
                message.MarkAccepted(result.MessageId, now, result.CreditsSpent);
                break;
            case DeliveryOutcome.Rejected:
                message.MarkRejected("O fornecedor não tem registo do envio.", now);
                break;
            default:
                message.AwaitReconciliation(now);
                break;
        }
    }

    private async Task ReconcileCreditsAsync(ISmsCredits credits, OutboxMessage message, GatewayResult result)
    {
        if (
            result.Outcome == DeliveryOutcome.Accepted
            && configuration is not SmsAccountConfiguration { ProviderBalance: true }
        )
        {
            // Best-effort: a lost settlement is retried by the wallet reconciler with the persisted charge.
            await walletRefunds.TrySettleWalletAsync(
                credits,
                message.OrganizationId,
                message.Id,
                result.CreditsSpent ?? message.CreditsSpent
            );
        }
        else if (result.Outcome == DeliveryOutcome.Rejected)
        {
            await TryRefundAsync(credits, message, "SMS não agendado pelo fornecedor");
        }
    }

    private async Task RequeueReconciliationAsync(DbContext db, Claimed item, CancellationToken ct)
    {
        try
        {
            db.ChangeTracker.Clear();
            var next = clock.GetUtcNow();
            await db.Set<OutboxMessage>()
                .Where(x =>
                    x.Id == item.Id
                    && x.Status == OutboxMessageStatus.Unknown
                    && x.OperatorClosedAt == null
                    && x.NextAttemptAt == item.NextAttemptAt
                )
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.NextAttemptAt, next), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(
                "Outbox: mensagem {Id} sem nova data de reconciliação ({ErrorType}).",
                item.Id,
                ex.GetType().Name
            );
        }
    }

    internal static bool HasMandatorySmsDeadline(OutboxMessage message)
    {
        return message.Channel == "sms"
            && message.MessageType is AppointmentNotificationPlanner.Reminder or BirthdaySchedule.MessageType;
    }

    /// <summary>Type chain and SQLSTATE of a failure, for logs of the delivery workers. Never the message: provider
    /// and database errors may quote recipients, message text or credentials.</summary>
    internal static (string Types, string? Code) DescribeFailure(Exception exception)
    {
        var types = new List<string>(4);
        string? code = null;
        for (
            var current = exception;
            current is not null && types.Count < 4;
            current = current.InnerException
        )
        {
            types.Add(current.GetType().Name);
            if (
                code is null
                && current is System.Data.Common.DbException { SqlState: { Length: 5 } state }
                && state.All(char.IsAsciiLetterOrDigit)
            )
            {
                code = state;
            }
        }

        return (string.Join('>', types), code);
    }

    // A delivery callback can arrive before the send HTTP call returns. Never overwrite its terminal result.
    internal static async Task<int> PersistAsync(
        DbContext db,
        OutboxMessage message,
        OutboxMessageStatus expected,
        CancellationToken ct,
        DateTimeOffset? expectedNextAttemptAt = null
    )
    {
        var query = db.Set<OutboxMessage>()
            .Where(x => x.Id == message.Id && x.Status == expected && x.OperatorClosedAt == null);
        if (expectedNextAttemptAt is { } claimedAt)
        {
            query = query.Where(x => x.NextAttemptAt == claimedAt);
        }

        var affected = await query.ExecuteUpdateAsync(
            set =>
                set.SetProperty(x => x.Status, message.Status)
                    .SetProperty(
                        x => x.Recipient,
                        x => x.Recipient.StartsWith(ErasedRecipient.Prefix) ? x.Recipient : message.Recipient
                    )
                    .SetProperty(x => x.AttemptCount, message.AttemptCount)
                    .SetProperty(x => x.MaxAttempts, message.MaxAttempts)
                    .SetProperty(x => x.NextAttemptAt, message.NextAttemptAt)
                    .SetProperty(x => x.AcceptedAt, message.AcceptedAt)
                    .SetProperty(x => x.CreditsSpent, message.CreditsSpent)
                    .SetProperty(x => x.DeliveredAt, message.DeliveredAt)
                    .SetProperty(x => x.FailedAt, message.FailedAt)
                    .SetProperty(x => x.ExternalMessageId, message.ExternalMessageId)
                    .SetProperty(
                        x => x.LastError,
                        x => x.Recipient.StartsWith(ErasedRecipient.Prefix) ? null : message.LastError
                    ),
            ct
        );
        db.Entry(message).State = EntityState.Detached;
        return affected;
    }

    /// <summary>The account's price, confirmed in configuration; null when either value is missing.</summary>
    private SmsPricing? ConfirmedPricing =>
        int.TryParse(configuration["USendit:CreditsPerSegmentPortugal"], out var pt)
        && pt > 0
        && int.TryParse(configuration["USendit:CreditsPerSegmentInternational"], out var intl)
        && intl > 0
            ? new SmsPricing(pt, intl)
            : null;

    /// <summary>The daily limits reset at midnight UTC; the message waits for that, and if it falls outside 08:00–21:00
    /// at the clinic (midnight in Lisbon, 23:00 in the Azores), for the next 08:00 there.</summary>
    internal static DateTimeOffset AfterDailyLimit(DateTimeOffset now, string? timeZone)
    {
        return WithinSendingWindow(
            new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero),
            timeZone
        );
    }

    internal static DateTimeOffset WithinSendingWindow(DateTimeOffset instant, string? timeZone)
    {
        TimeZoneInfo zone;
        try
        {
            zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone ?? "Europe/Lisbon");
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            zone = TimeZoneInfo.Utc;
        }

        var local = TimeZoneInfo.ConvertTime(instant, zone);
        if (local.Hour is >= 8 and < 21)
        {
            return instant;
        }

        var morning = (local.Hour < 8 ? local.Date : local.Date.AddDays(1)).AddHours(8);
        while (zone.IsInvalidTime(morning))
        {
            morning = morning.AddMinutes(1);
            if (morning.Hour >= 21)
            {
                morning = morning.Date.AddDays(1).AddHours(8);
            }
        }

        return LocalToUtc(morning, zone);
    }

    /// <summary>Converts a local clock time to UTC across DST transitions:
    /// invalid (skipped) times advance to the first valid minute; ambiguous times pick the earlier UTC instant.</summary>
    internal static DateTimeOffset LocalToUtc(DateTime local, TimeZoneInfo zone)
    {
        if (local.Kind == DateTimeKind.Utc)
        {
            throw new ArgumentException("Expected a local clock time.", nameof(local));
        }

        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(1);
        }

        if (zone.IsAmbiguousTime(local))
        {
            return new DateTimeOffset(local, zone.GetAmbiguousTimeOffsets(local).Max()).ToUniversalTime();
        }

        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }
}
