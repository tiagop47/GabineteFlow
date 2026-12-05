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
internal sealed class OutboxProcessor(
    IServiceScopeFactory scopeFactory,
    IDeliveryGate gate,
    TimeProvider clock,
    IConfiguration configuration,
    ILogger<OutboxProcessor> logger
) : BackgroundService
{
    private const int BatchSize = 10;
    private const string RetryDeadlinePassed =
        "Não enviado: não resta tempo para nova tentativa no horário de envio; contacte o paciente.";
    private static readonly TimeSpan StaleProcessing = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan ReconcileEvery = TimeSpan.FromMinutes(5);

    private sealed record Claimed(Guid Id, Guid OrganizationId, DateTimeOffset NextAttemptAt);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var configuredSeconds = configuration["Communications:PollIntervalSeconds"];
        if (!int.TryParse(configuredSeconds, out var seconds) || seconds is < 1 or > 4294967)
        {
            seconds = 5;
            if (configuredSeconds is not null)
                logger.LogWarning(
                    "Communications:PollIntervalSeconds invalid; using {Seconds} seconds.",
                    seconds
                );
        }
        var pollInterval = TimeSpan.FromSeconds(seconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var processed = await ProcessBatchAsync(stoppingToken) + await ReconcileAsync(stoppingToken);
                if (processed > 0)
                    continue;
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
        if (!gate.SendingEnabled && configuration is not SmsAccountConfiguration { StoredAccounts: true })
            return 0;
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<ICommunicationsDatabase>().Context;
        var now = clock.GetUtcNow();

        // A crash between claim and result leaves "Processing": its outcome cannot be known, so it is reconciled.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE communications.outbox_messages SET "Status" = {(int)OutboxMessageStatus.Unknown},
                "LastError" = 'Processamento interrompido; resultado por confirmar com o fornecedor.'
            WHERE "Status" = {(int)OutboxMessageStatus.Processing} AND "NextAttemptAt" < {now
                - StaleProcessing}
            """,
            ct
        );

        // Claim one row at a time so slow items (e.g. external XD birthday reads) or shutdowns never strand
        // unclaimed batch neighbours in Processing until StaleProcessing expires.
        var processed = 0;
        for (var i = 0; i < BatchSize && !ct.IsCancellationRequested; i++)
        {
            var claimNow = clock.GetUtcNow();
            var claimed = await db
                .Database.SqlQuery<Claimed>(
                    $"""
                    UPDATE communications.outbox_messages SET "Status" = {(int)
                        OutboxMessageStatus.Processing}, "NextAttemptAt" = {claimNow}
                    WHERE "Id" IN (
                        SELECT "Id" FROM communications.outbox_messages
                        WHERE "Status" = {(int)OutboxMessageStatus.Pending} AND "NextAttemptAt" <= {claimNow}
                        ORDER BY "NextAttemptAt" LIMIT 1
                        FOR UPDATE SKIP LOCKED)
                    RETURNING "Id", "OrganizationId", "NextAttemptAt"
                    """
                )
                .ToListAsync(ct);
            if (claimed.Count == 0)
                break;
            await DispatchAsync(services, claimed[0], ct);
            processed++;
        }
        return processed;
    }

    public async Task<int> ReconcileAsync(CancellationToken ct)
    {
        if (!gate.SendingEnabled && configuration is not SmsAccountConfiguration { StoredAccounts: true })
            return 0;
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<ICommunicationsDatabase>().Context;
        var now = clock.GetUtcNow();
        // Claim atomically: bump NextAttemptAt under FOR UPDATE SKIP LOCKED so concurrent instances do not
        // query GetPartnerEvents or race Refund/Accepted on the same Unknown message.
        var due = await db
            .Database.SqlQuery<Claimed>(
                $"""
                UPDATE communications.outbox_messages SET "NextAttemptAt" = {now}
                WHERE "Id" IN (
                    SELECT "Id" FROM communications.outbox_messages
                    WHERE "Status" = {(int)OutboxMessageStatus.Unknown}
                      AND "Channel" = 'sms'
                      AND "NextAttemptAt" <= {now - ReconcileEvery}
                    ORDER BY "NextAttemptAt" LIMIT {BatchSize}
                    FOR UPDATE SKIP LOCKED)
                RETURNING "Id", "OrganizationId", "NextAttemptAt"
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
                await RequeueReconciliationAsync(db, item.Id, ct);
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
        var accountSettings = services.GetService<ISmsAccountSource>() is { } accountSource
            ? await accountSource.LoadAsync(item.OrganizationId, ct)
            : null;
        using var account = (configuration as SmsAccountConfiguration)?.Begin(accountSettings);
        db.ChangeTracker.Clear();
        var message = await db.Set<OutboxMessage>()
            .SingleAsync(x => x.Id == item.Id && x.OrganizationId == item.OrganizationId, ct);
        if (!gate.ChannelReady("sms"))
        {
            message.AwaitReconciliation(clock.GetUtcNow());
            await PersistAsync(
                db,
                message,
                OutboxMessageStatus.Unknown,
                CancellationToken.None,
                item.NextAttemptAt
            );
            return;
        }
        var result = await services.GetRequiredService<ISmsGateway>().ReconcileAsync(message.Id, ct);
        var credits = services.GetRequiredService<ISmsCredits>();
        var now = clock.GetUtcNow();
        switch (result.Outcome)
        {
            case DeliveryOutcome.Accepted:
                message.MarkAccepted(result.MessageId, now);
                break;
            case DeliveryOutcome.Rejected:
                message.MarkRejected("O fornecedor não tem registo do envio.", now);
                break;
            default:
                message.AwaitReconciliation(now);
                break;
        }
        // Persist first with fencing check: credits must never move for a row this worker no longer owns.
        var affected = await PersistAsync(
            db,
            message,
            OutboxMessageStatus.Unknown,
            CancellationToken.None,
            item.NextAttemptAt
        );
        if (affected != 1)
            return;
        if (
            result.Outcome == DeliveryOutcome.Accepted
            && configuration is not SmsAccountConfiguration { ProviderBalance: true }
        )
            await credits.SettleAsync(
                message.OrganizationId,
                message.Id,
                result.CreditsSpent,
                CancellationToken.None
            );
        else if (result.Outcome == DeliveryOutcome.Rejected)
            await TryRefundAsync(credits, message, "SMS não agendado pelo fornecedor");
    }

    private async Task RequeueReconciliationAsync(DbContext db, Guid messageId, CancellationToken ct)
    {
        try
        {
            db.ChangeTracker.Clear();
            var next = clock.GetUtcNow();
            await db.Set<OutboxMessage>()
                .Where(x => x.Id == messageId && x.Status == OutboxMessageStatus.Unknown)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.NextAttemptAt, next), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(
                "Outbox: mensagem {Id} sem nova data de reconciliação ({ErrorType}).",
                messageId,
                ex.GetType().Name
            );
        }
    }

    private async Task DispatchAsync(IServiceProvider services, Claimed item, CancellationToken ct)
    {
        var db = services.GetRequiredService<ICommunicationsDatabase>().Context;
        db.ChangeTracker.Clear();
        // Load with CancellationToken.None so a cancellation right after claim still enters the try/finally
        // block and postpones back to Pending instead of stranding the row in Processing.
        var message = await db.Set<OutboxMessage>()
            .SingleAsync(
                x => x.Id == item.Id && x.OrganizationId == item.OrganizationId,
                CancellationToken.None
            );
        var attempt = new DispatchAttempt(
            message,
            services.GetRequiredService<ISmsCredits>(),
            services.GetRequiredService<IRecipientCooldown>(),
            services.GetRequiredService<ISendSafeguards>()
        );
        var attempted = false;
        try
        {
            ct.ThrowIfCancellationRequested();
            var (loaded, overlay) = await LoadAccountOverlayAsync(services, item, message, ct);
            if (!loaded)
                return;
            using var account = (configuration as SmsAccountConfiguration)?.Begin(overlay);

            if (await RejectExpiredMessageAsync(attempt))
                return;
            var channelReady = gate.ChannelReady(message.Channel);
            var mandatorySms = HasMandatorySmsDeadline(message);
            var context = await ResolveSendContextAsync(
                services,
                db,
                attempt,
                channelReady,
                mandatorySms,
                ct
            );
            if (context is null)
                return;
            if (!await CheckRecipientAndProviderAsync(attempt, context, mandatorySms, ct))
                return;

            var sms = message.Channel == "sms";
            var reserved = await ReserveQuotaAndCreditsAsync(attempt, context, sms, mandatorySms, ct);
            if (reserved is null)
                return;
            if (!await ReserveCooldownAsync(attempt, context, sms, ct))
                return;
            if (!await PrepareProviderRequestAsync(db, item, attempt, context, sms, ct))
                return;

            // From here the request may have arrived, even when the call throws.
            attempted = true;
            var result = await SendToProviderAsync(services, message, context, sms);
            await ApplyOutcomeAsync(attempt, context, result, sms, reserved.Value);
        }
        catch (Exception ex) when (!attempted)
        {
            await HandleBeforeSendFailureAsync(attempt, ex, ct);
        }
        catch (Exception ex)
        {
            HandleAfterSendFailure(message, ex);
        }
        finally
        {
            await CompleteDispatchAsync(db, item, attempt, attempted);
        }
    }

    private sealed class DispatchAttempt(
        OutboxMessage message,
        ISmsCredits credits,
        IRecipientCooldown cooldown,
        ISendSafeguards safeguards
    )
    {
        public OutboxMessage Message { get; } = message;
        public ISmsCredits Credits { get; } = credits;
        public IRecipientCooldown Cooldown { get; } = cooldown;
        public ISendSafeguards Safeguards { get; } = safeguards;
        public bool CooldownReserved { get; set; }
        public bool ProviderNotReached { get; set; }
        public string? RejectedRefundReason { get; set; }
    }

    private async Task<(bool Loaded, IReadOnlyDictionary<string, string?>? Overlay)> LoadAccountOverlayAsync(
        IServiceProvider services,
        Claimed item,
        OutboxMessage message,
        CancellationToken ct
    )
    {
        // Resolve only the account for this channel. SMS mode must never affect queued email.
        var smsAccount =
            message.Channel == "sms" && services.GetService<ISmsAccountSource>() is { } accountSource
                ? await accountSource.LoadAsync(item.OrganizationId, ct)
                : null;
        // Without a stored email account, only pin the mode and keep the platform Resend settings.
        EmailAccount? emailAccount = null;
        if (
            message.Channel == "email"
            && services.GetService<IEmailAccountSource>() is { } emailAccountSource
            && item.OrganizationId != Guid.Empty
        )
        {
            try
            {
                emailAccount = await emailAccountSource.LoadAsync(item.OrganizationId, ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                message.MarkFailed(
                    "Conta Resend da organização ilegível; envio de email bloqueado.",
                    clock.GetUtcNow()
                );
                return (false, null);
            }
        }
        var platformMode = (configuration as SmsAccountConfiguration)?.Baseline[
            "Communications:Delivery:Mode"
        ];
        var overlay =
            message.Channel == "sms" ? smsAccount : EmailAccountSettings.For(emailAccount, platformMode);
        return (true, overlay);
    }

    private async Task<bool> RejectExpiredMessageAsync(DispatchAttempt attempt)
    {
        var message = attempt.Message;
        if (message.ExpiresAt is { } expires && expires <= clock.GetUtcNow())
        {
            message.MarkRejected("Não enviado: o dia do aniversário terminou.", clock.GetUtcNow());
            await TryRefundAsync(attempt.Credits, message, "SMS de aniversário expirado");
            return true;
        }
        return false;
    }

    private async Task<DispatchContext?> ResolveSendContextAsync(
        IServiceProvider services,
        DbContext db,
        DispatchAttempt attempt,
        bool channelReady,
        bool mandatorySms,
        CancellationToken ct
    )
    {
        var message = attempt.Message;
        if (!channelReady && !mandatorySms)
        {
            // The channel lost a setting after this message was planned: it waits, nothing is attempted.
            message.Postpone(clock.GetUtcNow().AddMinutes(15));
            message.Note("Canal por configurar; ver o estado dos envios em Comunicações.");
            return null;
        }

        var context = await ResolveAsync(services, db, message, clock.GetUtcNow(), channelReady, ct);
        if (context.Denied == "quiet_hours")
        {
            message.Postpone(clock.GetUtcNow().AddMinutes(30));
            return null;
        }
        if (context.Denied is { } denied)
        {
            message.MarkRejected("Não enviado: " + denied, clock.GetUtcNow());
            // A retry may hold the reservation of an earlier attempt that never reached the provider.
            if (message.Channel == "sms")
                await TryRefundAsync(attempt.Credits, message, "SMS não enviado: " + denied);
            return null;
        }
        if (!channelReady)
        {
            MarkNotAttempted(
                message,
                "Canal por configurar; ver o estado dos envios em Comunicações.",
                clock.GetUtcNow(),
                context.RetryDeadline,
                context.TimeZone
            );
            if (message.Status == OutboxMessageStatus.Failed)
                await TryRefundAsync(attempt.Credits, message, "SMS sem horário útil para nova tentativa");
            return null;
        }
        if (context.RetryDeadline is { } retryDeadline && message.AttemptCount > 0)
        {
            var now = clock.GetUtcNow();
            if (now >= retryDeadline || WithinSendingWindow(now, context.TimeZone) != now)
            {
                await PostponeAsync(attempt, context, now);
                return null;
            }
        }

        // Before every check on the recipient: the allowed list and the cooldown judge the current contact.
        if (context.CurrentRecipient is { } currentRecipient)
            message.RedirectTo(currentRecipient);

        return context;
    }

    private async Task PostponeAsync(DispatchAttempt attempt, DispatchContext context, DateTimeOffset next)
    {
        var message = attempt.Message;
        if ((context.RetryDeadline ?? message.ExpiresAt) is not { } deadline)
        {
            message.Postpone(next);
            return;
        }
        if (context.RetryDeadline is not null)
            next = WithinSendingWindow(next, context.TimeZone);
        if (next < deadline)
            message.Postpone(next);
        else
        {
            message.FailBeforeRetry(RetryDeadlinePassed, clock.GetUtcNow());
            await TryRefundAsync(attempt.Credits, message, "SMS sem horário útil para nova tentativa");
        }
    }

    private async Task<bool> CheckRecipientAndProviderAsync(
        DispatchAttempt attempt,
        DispatchContext context,
        bool mandatorySms,
        CancellationToken ct
    )
    {
        var message = attempt.Message;
        if (!attempt.Safeguards.RecipientAllowed(message.Channel, message.Recipient))
        {
            // Sandbox / first launch: only listed recipients receive anything. Nothing was reserved yet.
            message.MarkRejected(
                "Não enviado: destinatário fora da lista de destinatários permitidos.",
                clock.GetUtcNow()
            );
            if (mandatorySms)
                await TryRefundAsync(attempt.Credits, message, "Destinatário fora da lista permitida");
            return false;
        }
        if (await attempt.Safeguards.BlockedUntilAsync(message.Channel, ct) is { } blockedUntil)
        {
            // The provider failed repeatedly: wait without counting an attempt.
            await PostponeAsync(attempt, context, blockedUntil);
            return false;
        }
        return true;
    }

    private async Task<int?> ReserveQuotaAndCreditsAsync(
        DispatchAttempt attempt,
        DispatchContext context,
        bool sms,
        bool mandatorySms,
        CancellationToken ct
    )
    {
        var message = attempt.Message;
        if (sms && ConfirmedPricing is null)
        {
            // Confirmed account pricing is required to check the SMS budget.
            message.MarkRejected(
                "Não enviado: preço por segmento SMS não confirmado (USendit:CreditsPerSegment…).",
                clock.GetUtcNow()
            );
            if (mandatorySms)
                await TryRefundAsync(attempt.Credits, message, "Preço por segmento SMS não confirmado");
            return null;
        }
        var reserved = sms
            ? ConfirmedPricing!.Credits(
                message.Recipient.TrimStart('+'),
                SmsSegmentEstimator.Estimate(message.Content).Segments
            )
            : 0;
        var quotaUnits = sms ? reserved : 1;
        if (
            !await attempt.Safeguards.TryConsumeQuotaAsync(
                message.OrganizationId,
                message.Id,
                message.Channel,
                quotaUnits,
                ct
            )
        )
        {
            // Defer to the next UTC day within the sending window, without counting an attempt.
            await PostponeAsync(attempt, context, AfterDailyLimit(clock.GetUtcNow(), context.TimeZone));
            if (message.Status == OutboxMessageStatus.Pending)
                message.Note("Limite diário de envios atingido; adiada para amanhã.");
            return null;
        }
        if (sms && configuration is not SmsAccountConfiguration { ProviderBalance: true })
        {
            if (!await attempt.Credits.TryReserveAsync(message.OrganizationId, message.Id, reserved, ct))
            {
                // D3: an exhausted balance is terminal; reception sees the failed message.
                message.MarkRejected(
                    "Créditos SMS insuficientes; avisar o paciente à mão.",
                    clock.GetUtcNow()
                );
                return null;
            }
        }
        return reserved;
    }

    private async Task<bool> ReserveCooldownAsync(
        DispatchAttempt attempt,
        DispatchContext context,
        bool sms,
        CancellationToken ct
    )
    {
        var message = attempt.Message;
        // The reservation may commit before reporting an error, so allow cleanup from this point.
        attempt.CooldownReserved = true;
        var reservation = await attempt.Cooldown.ReserveAsync(
            message.OrganizationId,
            message.Channel,
            message.Recipient,
            message.EventKey,
            context.PatientId?.ToString("N"),
            ct
        );
        // A definite refusal leaves nothing of ours to release.
        attempt.CooldownReserved = reservation.Acquired;
        if (!attempt.CooldownReserved)
        {
            if (context.RetryDeadline is not null && reservation.IntervalRemaining is { } interval)
            {
                await PostponeAsync(attempt, context, clock.GetUtcNow() + interval);
                return false;
            }

            // An existing event or an unclassified conflict stays bounded.
            // The reservation is kept for the next attempt and returned only when the message gives up.
            message.MarkFailed(
                "Aguardar: mensagem recente para este destinatário ou evento já reservado.",
                clock.GetUtcNow()
            );
            if (sms && message.Status == OutboxMessageStatus.Failed)
                await TryRefundAsync(attempt.Credits, message, "Bloqueado pelo intervalo entre mensagens");
            return false;
        }
        return true;
    }

    private async Task<bool> PrepareProviderRequestAsync(
        DbContext db,
        Claimed item,
        DispatchAttempt attempt,
        DispatchContext context,
        bool sms,
        CancellationToken ct
    )
    {
        var message = attempt.Message;
        // Persist the destination for callback matching after erasure, only while this claim still owns the row.
        var ready = await db.Set<OutboxMessage>()
            .Where(x =>
                x.Id == message.Id
                && x.Status == OutboxMessageStatus.Processing
                && x.NextAttemptAt == item.NextAttemptAt
                && !x.Recipient.StartsWith(ErasedRecipient.Prefix)
            )
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Recipient, message.Recipient), ct);
        if (ready == 0)
        {
            message.MarkRejected(
                "Não enviado: mensagem retirada antes do pedido ao fornecedor.",
                clock.GetUtcNow()
            );
            await TryReleaseCooldownAsync(attempt.Cooldown, message);
            if (sms)
                await TryRefundAsync(attempt.Credits, message, "Mensagem retirada antes do pedido");
            return false;
        }
        ct.ThrowIfCancellationRequested();
        var sendAt = clock.GetUtcNow();
        if (
            (context.RetryDeadline ?? message.ExpiresAt) is { } cutoff
            && (
                sendAt >= cutoff
                || (
                    context.RetryDeadline is not null
                    && message.AttemptCount > 0
                    && WithinSendingWindow(sendAt, context.TimeZone) != sendAt
                )
            )
        )
        {
            await TryReleaseCooldownAsync(attempt.Cooldown, message);
            await PostponeAsync(attempt, context, sendAt);
            return false;
        }
        return true;
    }

    private static async Task<GatewayResult> SendToProviderAsync(
        IServiceProvider services,
        OutboxMessage message,
        DispatchContext context,
        bool sms
    )
    {
        // Let the provider timeout govern the request so shutdown can still persist its result.
        return sms
            ? await services
                .GetRequiredService<ISmsGateway>()
                .SendAsync(
                    new SmsSubmission(message.Id, message.Recipient, message.Content, context.SmsSender!),
                    CancellationToken.None
                )
            : await services
                .GetRequiredService<IEmailGateway>()
                .SendAsync(
                    new EmailSubmission(
                        message.Id,
                        message.Recipient,
                        message.RecipientName,
                        message.Subject ?? context.ClinicName,
                        message.Content,
                        context.ClinicName,
                        message.OrganizationId
                    ),
                    CancellationToken.None
                );
    }

    private async Task ApplyOutcomeAsync(
        DispatchAttempt attempt,
        DispatchContext context,
        GatewayResult result,
        bool sms,
        int reserved
    )
    {
        var message = attempt.Message;
        switch (result.Outcome)
        {
            case DeliveryOutcome.Accepted:
                message.MarkAccepted(result.MessageId, clock.GetUtcNow());
                if (sms && configuration is not SmsAccountConfiguration { ProviderBalance: true })
                    await attempt.Credits.SettleAsync(
                        message.OrganizationId,
                        message.Id,
                        result.CreditsSpent ?? reserved,
                        CancellationToken.None
                    );
                break;
            case DeliveryOutcome.Unknown:
                message.MarkUnknown(
                    "Resultado desconhecido (" + result.ErrorCode + "); a confirmar com o fornecedor."
                );
                break;
            case DeliveryOutcome.NotAttempted:
                // Release the event reservation. Wallet credits remain reserved across safe retries.
                await attempt.Cooldown.ReleaseAsync(
                    message.OrganizationId,
                    message.Channel,
                    message.EventKey,
                    CancellationToken.None
                );
                MarkNotAttempted(
                    message,
                    "Não enviado (" + result.ErrorCode + "); nova tentativa automática.",
                    clock.GetUtcNow(),
                    context.RetryDeadline,
                    context.TimeZone
                );
                attempt.ProviderNotReached = true;
                if (sms && message.Status == OutboxMessageStatus.Failed)
                    await TryRefundAsync(attempt.Credits, message, "SMS não enviado: " + result.ErrorCode);
                break;
            case DeliveryOutcome.Rejected:
                message.MarkRejected("Não enviado (" + result.ErrorCode + ").", clock.GetUtcNow());
                if (sms)
                    attempt.RejectedRefundReason = "SMS não enviado: " + result.ErrorCode;
                break;
            default:
                throw new InvalidOperationException("Unexpected provider outcome.");
        }
        await attempt.Safeguards.RecordOutcomeAsync(message.Channel, result.Outcome, CancellationToken.None);
    }

    private async Task HandleBeforeSendFailureAsync(
        DispatchAttempt attempt,
        Exception ex,
        CancellationToken ct
    )
    {
        var message = attempt.Message;
        // Shutdown before the request postpones the message without counting an attempt.
        if (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var (errorType, errorCode) = DescribeFailure(ex);
            logger.LogError(
                "Outbox: mensagem {Id} falhou antes do envio ({ErrorType}, {ErrorCode}); nova tentativa.",
                message.Id,
                errorType,
                errorCode
            );
        }
        if (message.Status == OutboxMessageStatus.Processing)
        {
            if (ct.IsCancellationRequested)
                message.Postpone(clock.GetUtcNow());
            else
                message.MarkFailed(
                    "Erro interno antes do envio; nova tentativa automática.",
                    clock.GetUtcNow()
                );
        }
        // A reservation made for this attempt must not block the retry: nothing reached the provider.
        if (attempt.CooldownReserved)
            await TryReleaseCooldownAsync(attempt.Cooldown, message);
        if (message.Channel == "sms" && message.Status == OutboxMessageStatus.Failed)
            await TryRefundAsync(attempt.Credits, message, "SMS não enviado: erro interno");
    }

    private void HandleAfterSendFailure(OutboxMessage message, Exception ex)
    {
        // After the provider call the request may have arrived: never repeated, reconciled instead.
        if (message.Status == OutboxMessageStatus.Processing)
            message.MarkUnknown("Erro depois do pedido ao fornecedor; resultado por confirmar.");
        var (errorType, errorCode) = DescribeFailure(ex);
        logger.LogError(
            "Outbox: mensagem {Id} falhou depois do pedido ao fornecedor ({ErrorType}, {ErrorCode}).",
            message.Id,
            errorType,
            errorCode
        );
    }

    private async Task CompleteDispatchAsync(
        DbContext db,
        Claimed item,
        DispatchAttempt attempt,
        bool attempted
    )
    {
        var message = attempt.Message;
        // The durable claim is fenced by its timestamp. If persistence fails, stale recovery can
        // only move Processing to Unknown. It must never turn that claim into a retry.
        if ((!attempted || attempt.ProviderNotReached) && message.Status != OutboxMessageStatus.Processing)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(CancellationToken.None);
            if (
                await PersistAsync(
                    db,
                    message,
                    OutboxMessageStatus.Processing,
                    CancellationToken.None,
                    item.NextAttemptAt
                ) == 1
            )
            {
                await SendSafeguards.ReleaseQuotaAsync(db, message, CancellationToken.None);
                if (
                    message.Status == OutboxMessageStatus.Failed
                    && await db.Set<SendQuotaUsage>()
                        .AnyAsync(x => x.MessageId == message.Id && x.Units == null, CancellationToken.None)
                )
                {
                    logger.LogWarning(
                        "Outbox: quota legada da mensagem {MessageId}, empresa {OrganizationId}, requer reconciliação.",
                        message.Id,
                        message.OrganizationId
                    );
                }
            }
            await transaction.CommitAsync(CancellationToken.None);
        }
        else
        {
            var affected = await PersistAsync(
                db,
                message,
                OutboxMessageStatus.Processing,
                CancellationToken.None,
                item.NextAttemptAt
            );
            // Durably record the rejection before attempting the refund, and only for this worker's claim.
            if (affected == 1 && attempt.RejectedRefundReason is { } refundReason)
                await TryRefundAsync(attempt.Credits, message, refundReason);
        }
        logger.LogInformation(
            "Outbox: mensagem {Id} ({Channel}) → {Status}.",
            message.Id,
            message.Channel,
            message.Status
        );
    }

    internal static void MarkNotAttempted(
        OutboxMessage message,
        string reason,
        DateTimeOffset now,
        DateTimeOffset? deadline,
        string? timeZone
    )
    {
        if (deadline is null || !HasMandatorySmsDeadline(message))
        {
            message.MarkFailed(reason, now);
            return;
        }

        // The delay grows with total attempts. Proven retries preserve the separate bounded budget.
        var delay = TimeSpan.FromMinutes(Math.Pow(4, Math.Min(message.AttemptCount, 3)));
        var next = WithinSendingWindow(now + delay, timeZone);
        if (next < deadline.Value)
            message.MarkFailed(reason, now, provenRetryAt: next);
        else
            message.MarkRejected(RetryDeadlinePassed, now);
    }

    private static bool HasMandatorySmsDeadline(OutboxMessage message) =>
        message.Channel == "sms"
        && message.MessageType is AppointmentNotificationPlanner.Reminder or BirthdaySchedule.MessageType;

    private async Task TryRefundAsync(ISmsCredits credits, OutboxMessage message, string reason)
    {
        try
        {
            // Idempotent and a no-op without a reservation; never lets a refund error hide the message state.
            await credits.RefundAsync(message.OrganizationId, message.Id, reason, CancellationToken.None);
        }
        catch (Exception ex)
        {
            var (errorType, errorCode) = DescribeFailure(ex);
            logger.LogError(
                "Outbox: devolução de créditos da mensagem {Id} falhou ({ErrorType}, {ErrorCode}).",
                message.Id,
                errorType,
                errorCode
            );
        }
    }

    private async Task TryReleaseCooldownAsync(IRecipientCooldown cooldown, OutboxMessage message)
    {
        try
        {
            await cooldown.ReleaseAsync(
                message.OrganizationId,
                message.Channel,
                message.EventKey,
                CancellationToken.None
            );
        }
        catch (Exception ex)
        {
            // The row keeps a reservation that ends with the retention window; the message state is not hidden.
            var (errorType, errorCode) = DescribeFailure(ex);
            logger.LogError(
                "Outbox: libertação da reserva da mensagem {Id} falhou ({ErrorType}, {ErrorCode}).",
                message.Id,
                errorType,
                errorCode
            );
        }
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
                code = state;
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
        var query = db.Set<OutboxMessage>().Where(x => x.Id == message.Id && x.Status == expected);
        if (expectedNextAttemptAt is { } claimedAt)
            query = query.Where(x => x.NextAttemptAt == claimedAt);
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
            ? new(pt, intl)
            : null;

    /// <summary>PatientId: identity resolved by the server, so a changed contact cannot dodge the cooldown.
    /// CurrentRecipient: set when the patient's contact is no longer the one the message was planned for.</summary>
    private sealed record DispatchContext(
        string? Denied,
        string ClinicName,
        string? SmsSender,
        Guid? PatientId = null,
        string? CurrentRecipient = null,
        string? TimeZone = null,
        DateTimeOffset? RetryDeadline = null
    );

    /// <summary>The daily limits reset at midnight UTC; the message waits for that, and if it falls outside 08:00–21:00
    /// at the clinic (midnight in Lisbon, 23:00 in the Azores), for the next 08:00 there.</summary>
    internal static DateTimeOffset AfterDailyLimit(DateTimeOffset now, string? timeZone) =>
        WithinSendingWindow(new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero), timeZone);

    private static DateTimeOffset WithinSendingWindow(DateTimeOffset instant, string? timeZone)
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
            return instant;
        var morning = (local.Hour < 8 ? local.Date : local.Date.AddDays(1)).AddHours(8);
        while (zone.IsInvalidTime(morning))
        {
            morning = morning.AddMinutes(1);
            if (morning.Hour >= 21)
                morning = morning.Date.AddDays(1).AddHours(8);
        }
        if (zone.IsAmbiguousTime(morning))
            return new DateTimeOffset(morning, zone.GetAmbiguousTimeOffsets(morning).Max()).ToUniversalTime();
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(morning, zone), TimeSpan.Zero);
    }

    /// <summary>Rules again at send time: a reminder planned days ago must respect today's settings,
    /// preferences, licence and appointment state.</summary>
    private static async Task<DispatchContext> ResolveAsync(
        IServiceProvider services,
        DbContext db,
        OutboxMessage message,
        DateTimeOffset now,
        bool channelReady,
        CancellationToken ct
    )
    {
        var clinic = await db.Set<Clinic>()
            .AsNoTracking()
            .Where(x => x.Id == message.ClinicId)
            .Select(x => new { x.Name, x.TimeZone })
            .SingleAsync(ct);
        var settings = await db.Set<CommunicationSettings>()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == message.ClinicId, ct);
        var channel = message.Channel == "sms" ? CommunicationChannel.Sms : CommunicationChannel.Email;
        var accountConfiguration = services.GetService<SmsAccountConfiguration>();
        var sender = accountConfiguration is { StoredAccounts: true }
            ? accountConfiguration["USendit:Sender"]
            : settings?.SmsSender;
        DispatchContext Deny(string code) => new(code, clinic.Name, sender, TimeZone: clinic.TimeZone);
        if (settings is null)
            return Deny("comunicações não configuradas");
        if (
            message.TemplateId is { } templateId
            && !await db.Set<MessageTemplate>()
                .AnyAsync(
                    x =>
                        x.Id == templateId
                        && x.ClinicId == message.ClinicId
                        && x.Active
                        && x.Channel == message.Channel,
                    ct
                )
        )
            return Deny("modelo removido ou desativado");
        if (channelReady && channel == CommunicationChannel.Sms && string.IsNullOrWhiteSpace(sender))
            return Deny("remetente SMS não configurado");

        var licensed =
            services.GetService<ICommunicationsLicensing>() is { } licensing
            && await licensing.IsLicensedAsync(message.OrganizationId, ct);
        var channelLicensed =
            services.GetService<ICommunicationsLicensing>() is { } channelLicensing
            && await channelLicensing.IsChannelLicensedAsync(message.OrganizationId, message.Channel, ct);
        // Without a known recipient record nothing is authorized.
        var preferences = new RecipientPreferences(false, new(false, false), new(false, false));
        Guid? patientId = null;
        string? currentRecipient = null;
        DateTimeOffset? retryDeadline = null;
        if (message.AppointmentId is { } appointmentId)
        {
            var appointment = await db.Set<Appointment>()
                .AsNoTracking()
                .Where(x => x.Id == appointmentId && x.ClinicId == message.ClinicId)
                .Select(x => new
                {
                    x.PatientId,
                    x.Status,
                    x.StartsAt,
                })
                .SingleOrDefaultAsync(ct);
            if (appointment is null)
                return Deny("consulta inexistente");
            if (HasMandatorySmsDeadline(message))
                retryDeadline = appointment.StartsAt;
            if (
                message.MessageType != AppointmentNotificationPlanner.Cancellation
                && (
                    appointment.StartsAt <= now
                    || appointment.Status is AppointmentStatus.Completed or AppointmentStatus.NoShow
                )
            )
                return Deny("consulta terminada ou hora da consulta ultrapassada");
            if (
                appointment.Status == AppointmentStatus.Cancelled
                && message.MessageType != AppointmentNotificationPlanner.Cancellation
            )
                return Deny("consulta cancelada");
            // Rescheduled after this message was planned (even while it was being processed): its text has the
            // old time. The new time has its own messages.
            if (
                message.AppointmentStartsAt is { } planned
                && planned != appointment.StartsAt
                && message.MessageType != AppointmentNotificationPlanner.Cancellation
            )
                return Deny("consulta reagendada; mensagem do horário antigo não enviada");
            var patient = await db.Set<Patient>()
                .AsNoTracking()
                .Where(x => x.OrganizationId == message.OrganizationId && x.Id == appointment.PatientId)
                .Select(x => new
                {
                    x.Active,
                    x.Phone,
                    x.Email,
                })
                .SingleOrDefaultAsync(ct);
            if (patient is null)
                return Deny("paciente inexistente");
            try
            {
                // Compared in the format the message was planned with: the record may hold "912345678".
                var current =
                    message.Channel == "sms"
                        ? AppointmentNotificationPlanner.InternationalPhone(patient.Phone)
                        : patient.Email;
                if (string.IsNullOrWhiteSpace(current))
                    return Deny("paciente sem contacto utilizável");
                // The former contact never receives it; the text does not depend on the contact.
                if (
                    RecipientGuard.NormalizeRecipient(message.Channel, current)
                    != RecipientGuard.NormalizeRecipient(message.Channel, message.Recipient)
                )
                    currentRecipient = current.Trim();
            }
            catch (ArgumentException)
            {
                return Deny("contacto do paciente inválido");
            }
            patientId = appointment.PatientId;
            var granted = await db.Set<CommunicationPreferences>()
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    x => x.OrganizationId == message.OrganizationId && x.PatientId == appointment.PatientId,
                    ct
                );
            // Notices about the patient's own appointment go unless refused; promotion always needs consent.
            preferences = new RecipientPreferences(
                !patient.Active,
                new(granted?.TransactionalSmsAllowed ?? true, granted?.PromotionalSmsConsent ?? false),
                new(granted?.TransactionalEmailAllowed ?? true, granted?.PromotionalEmailConsent ?? false)
            );
        }

        if (message.MessageType == BirthdaySchedule.MessageType)
        {
            if (
                !settings.BirthdaySmsEnabled
                || message.BirthdayPatientId is not { } birthdayPatient
                || message.ExpiresAt is not { } end
                || end <= now
            )
                return Deny("aniversário desligado, inválido ou expirado");
            var window = BirthdaySchedule.Window(now, clinic.TimeZone);
            if (now < window.Noon || end != window.End)
                return Deny("fora do dia ou hora do aniversário");
            var patient = await db.Set<Patient>()
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    x => x.OrganizationId == message.OrganizationId && x.Id == birthdayPatient,
                    ct
                );
            if (patient is null || !patient.Active)
                return Deny("paciente inexistente ou inativo");
            var link = await db.Set<ExternalCustomerReference>()
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    x =>
                        x.ClinicId == message.ClinicId
                        && x.PatientId == birthdayPatient
                        && (
                            message.BirthdayConnectionId == null
                            || x.ConnectionId == message.BirthdayConnectionId
                        ),
                    ct
                );
            var date = patient.BirthDate;
            if (link is not null)
            {
                if (services.GetService<IBirthdaySource>() is not { } birthdaySource)
                    return Deny("fonte XD indisponível");
                var snapshot = await birthdaySource.ReadAsync(message.ClinicId, [link.CustomerKey], ct);
                if (snapshot.ConnectionId != link.ConnectionId)
                    return Deny("sem ligação XD atual");
                date = snapshot
                    .Customers.FirstOrDefault(x =>
                        string.Equals(x.CustomerKey, link.CustomerKey, StringComparison.OrdinalIgnoreCase)
                    )
                    ?.BirthDate;
            }
            else if (
                message.BirthdayConnectionId is not null
                || await db.Set<ExternalCustomerReference>().AnyAsync(x => x.PatientId == birthdayPatient, ct)
            )
                return Deny("ligação XD alterada ou noutro gabinete");
            if (date is null || !BirthdaySchedule.Matches(date.Value, window.Day))
                return Deny("sem aniversário válido confirmado na origem da ficha");
            try
            {
                var current = AppointmentNotificationPlanner.InternationalPhone(patient.Phone);
                if (
                    RecipientGuard.NormalizeRecipient("sms", current ?? "")
                    != RecipientGuard.NormalizeRecipient("sms", message.Recipient)
                )
                    currentRecipient = current;
            }
            catch (ArgumentException)
            {
                return Deny("contacto do paciente inválido");
            }
            var granted = await db.Set<CommunicationPreferences>()
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    x => x.OrganizationId == message.OrganizationId && x.PatientId == birthdayPatient,
                    ct
                );
            // Its own choice, not the campaign consent: only a recorded birthday refusal stops it.
            preferences = new(false, new(false, granted?.BirthdaySmsAllowed ?? true), new(false, false));
            patientId = birthdayPatient;
            retryDeadline = end;
        }

        var decision = CommunicationPolicy.Evaluate(
            new CommunicationPolicyContext(
                channel,
                message.Purpose == "promotional"
                    ? CommunicationPurpose.Promotional
                    : CommunicationPurpose.Transactional,
                SendingEnabled: true,
                OrganizationEnabled: true,
                licensed,
                channelLicensed,
                channelLicensed,
                Authorized: true,
                settings.ChannelEnabled(channel),
                HasRecipient: !string.IsNullOrWhiteSpace(message.Recipient),
                preferences,
                TimeOnly.FromDateTime(
                    TimeZoneInfo
                        .ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(clinic.TimeZone))
                        .DateTime
                ),
                // Quiet hours are labelled "for campaigns"; birthdays keep the mandatory 12:00 send.
                message.Purpose == "promotional"
                && message.MessageType != BirthdaySchedule.MessageType
                    ? settings.QuietHours
                    : null
            )
        );
        return decision.Allowed
            ? new(null, clinic.Name, sender, patientId, currentRecipient, clinic.TimeZone, retryDeadline)
            : Deny(decision.Code);
    }
}
