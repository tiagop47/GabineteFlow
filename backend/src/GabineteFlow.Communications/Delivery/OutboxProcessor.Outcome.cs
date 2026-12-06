using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace GabineteFlow.Communications;

/// <summary>Provider outcome handling, proven retry scheduling, failure handling, fenced persistence,
/// and best-effort credit/cooldown compensation.</summary>
internal sealed partial class OutboxProcessor
{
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
                // Release the event reservation after fencing. Wallet credits remain reserved across safe retries.
                attempt.ReleaseCooldownOnCommit = true;
                MarkNotAttempted(
                    message,
                    "Não enviado (" + result.ErrorCode + "); nova tentativa automática.",
                    clock.GetUtcNow(),
                    context.RetryDeadline,
                    context.TimeZone
                );
                attempt.ProviderNotReached = true;
                if (sms && message.Status == OutboxMessageStatus.Failed)
                    attempt.RefundReason = "SMS não enviado: " + result.ErrorCode;
                break;
            case DeliveryOutcome.Rejected:
                message.MarkRejected("Não enviado (" + result.ErrorCode + ").", clock.GetUtcNow());
                if (sms)
                    attempt.RefundReason = "SMS não enviado: " + result.ErrorCode;
                break;
            default:
                throw new InvalidOperationException("Unexpected provider outcome.");
        }
        await attempt.Safeguards.RecordOutcomeAsync(message.Channel, result.Outcome, CancellationToken.None);
    }

    private void HandleBeforeSendFailure(DispatchAttempt attempt, Exception ex, CancellationToken ct)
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
            attempt.ReleaseCooldownOnCommit = true;
        if (message.Channel == "sms" && message.Status == OutboxMessageStatus.Failed)
            attempt.RefundReason ??= "SMS não enviado: erro interno";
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
        var releaseQuota =
            (!attempted || attempt.ProviderNotReached) && message.Status != OutboxMessageStatus.Processing;
        var releaseCooldownInTx = attempt.ReleaseCooldownOnCommit && attempt.Cooldown is RecipientGuard;
        var refundInTx = attempt.RefundReason is not null && attempt.Credits is SmsCreditService;
        int affected;
        if (releaseQuota || releaseCooldownInTx || refundInTx)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(CancellationToken.None);
            affected = await PersistAsync(
                db,
                message,
                OutboxMessageStatus.Processing,
                CancellationToken.None,
                item.NextAttemptAt
            );
            if (affected == 1)
                await ApplyInTransactionCompensationAsync(
                    db,
                    transaction,
                    attempt,
                    releaseQuota,
                    releaseCooldownInTx,
                    refundInTx
                );
            await transaction.CommitAsync(CancellationToken.None);
        }
        else
        {
            affected = await PersistAsync(
                db,
                message,
                OutboxMessageStatus.Processing,
                CancellationToken.None,
                item.NextAttemptAt
            );
        }
        // Any remaining compensation (e.g., non-PostgreSQL test doubles) runs only when this claim won.
        if (affected == 1)
            await ApplyFencedCompensationAsync(attempt);
        logger.LogInformation(
            "Outbox: mensagem {Id} ({Channel}) → {Status}.",
            message.Id,
            message.Channel,
            message.Status
        );
    }

    private async Task ApplyInTransactionCompensationAsync(
        DbContext db,
        IDbContextTransaction transaction,
        DispatchAttempt attempt,
        bool releaseQuota,
        bool releaseCooldownInTx,
        bool refundInTx
    )
    {
        var message = attempt.Message;
        if (releaseQuota)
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
        if (releaseCooldownInTx)
        {
            await RecipientGuard.ReleaseReservationAsync(db, configuration, message, CancellationToken.None);
            attempt.CooldownReserved = false;
            attempt.ReleaseCooldownOnCommit = false;
        }
        if (
            refundInTx
            && attempt.Credits is SmsCreditService creditService
            && db.Database.GetDbConnection() is NpgsqlConnection connection
            && transaction.GetDbTransaction() is NpgsqlTransaction npgsqlTx
        )
        {
            var reason = attempt.RefundReason!.Trim();
            if (reason.Length > 200)
                reason = reason[..200];
            await creditService.RefundInTransactionAsync(
                connection,
                npgsqlTx,
                message.OrganizationId,
                message.Id,
                reason,
                CancellationToken.None
            );
            attempt.RefundReason = null;
        }
    }

    private async Task ApplyFencedCompensationAsync(DispatchAttempt attempt)
    {
        if (attempt.ReleaseCooldownOnCommit)
        {
            await TryReleaseCooldownAsync(attempt.Cooldown, attempt.Message);
            attempt.CooldownReserved = false;
        }
        if (attempt.RefundReason is { } refundReason)
            await TryRefundAsync(attempt.Credits, attempt.Message, refundReason);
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
}
