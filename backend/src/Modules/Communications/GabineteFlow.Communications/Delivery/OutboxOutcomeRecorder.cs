using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace GabineteFlow.Communications;

/// <summary>Handles provider delivery outcomes, proven retry scheduling, failure handling,
/// fenced persistence, and transactional/best-effort credit &amp; cooldown compensation (SRP).</summary>
internal sealed class OutboxOutcomeRecorder(
    TimeProvider clock,
    IConfiguration configuration,
    OutboxWalletRefundReconciler walletRefunds,
    ILogger logger
)
{
    private const string RetryDeadlinePassed =
        "Não enviado: não resta tempo para nova tentativa no horário de envio; contacte o paciente.";

    public async Task ApplyOutcomeAsync(
        OutboxProcessor.DispatchAttempt attempt,
        DispatchContext context,
        GatewayResult result
    )
    {
        var message = attempt.Message;
        switch (result.Outcome)
        {
            case DeliveryOutcome.Accepted:
                // The reported charge is persisted with the acceptance; the wallet settles it after the
                // commit and the reconciler retries a lost settlement — a settlement error never turns an
                // accepted send Unknown.
                message.MarkAccepted(result.MessageId, clock.GetUtcNow(), result.CreditsSpent);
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
                if (message.Status == OutboxMessageStatus.Failed)
                {
                    attempt.SetSmsRefundReason("SMS não enviado: " + result.ErrorCode);
                }

                break;
            case DeliveryOutcome.Rejected:
                message.MarkRejected("Não enviado (" + result.ErrorCode + ").", clock.GetUtcNow());
                attempt.SetSmsRefundReason("SMS não enviado: " + result.ErrorCode);
                break;
            default:
                throw new InvalidOperationException("Unexpected provider outcome.");
        }

        await attempt.Safeguards.RecordOutcomeAsync(message.Channel, result.Outcome, CancellationToken.None);
    }

    public void HandleBeforeSendFailure(
        OutboxProcessor.DispatchAttempt attempt,
        Exception ex,
        CancellationToken ct
    )
    {
        var message = attempt.Message;
        // Shutdown before the request postpones the message without counting an attempt.
        if (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var (errorType, errorCode) = OutboxProcessor.DescribeFailure(ex);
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
            {
                message.Postpone(clock.GetUtcNow());
            }
            else
            {
                message.MarkFailed(
                    "Erro interno antes do envio; nova tentativa automática.",
                    clock.GetUtcNow()
                );
            }
        }

        // A reservation made for this attempt must not block the retry: nothing reached the provider.
        if (attempt.CooldownReserved)
        {
            attempt.ReleaseCooldownOnCommit = true;
        }

        if (message.Status == OutboxMessageStatus.Failed && attempt.RefundReason is null)
        {
            attempt.SetSmsRefundReason("SMS não enviado: erro interno");
        }
    }

    public void HandleAfterSendFailure(OutboxMessage message, Exception ex)
    {
        // After the provider call the request may have arrived: never repeated, reconciled instead.
        if (message.Status == OutboxMessageStatus.Processing)
        {
            message.MarkUnknown("Erro depois do pedido ao fornecedor; resultado por confirmar.");
        }

        var (errorType, errorCode) = OutboxProcessor.DescribeFailure(ex);
        logger.LogError(
            "Outbox: mensagem {Id} falhou depois do pedido ao fornecedor ({ErrorType}, {ErrorCode}).",
            message.Id,
            errorType,
            errorCode
        );
    }

    public async Task CompleteDispatchAsync(
        DbContext db,
        OutboxProcessor.Claimed item,
        OutboxProcessor.DispatchAttempt attempt,
        bool attempted
    )
    {
        var message = attempt.Message;
        var compensation = new DispatchCompensation(
            (!attempted || attempt.ProviderNotReached) && message.Status != OutboxMessageStatus.Processing,
            attempt.ReleaseCooldownOnCommit && attempt.Cooldown is RecipientGuard,
            configuration is not SmsAccountConfiguration { ProviderBalance: true }
            && attempt.Credits is SmsCreditService
                ? attempt.RefundReason
                : null
        );
        var affected = compensation.Required
            ? await CompleteWithCompensationAsync(db, item, attempt, compensation)
            : await PersistUncompensatedDispatchAsync(db, item, message);
        if (affected != 1)
        {
            return;
        }

        await ApplyFencedCompensationAsync(attempt, compensation);
        await TrySettleAcceptedAsync(item, attempt);
        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation(
                "Outbox: mensagem {Id} ({Channel}) → {Status}.",
                message.Id,
                message.Channel,
                message.Status
            );
        }
    }

    private sealed record DispatchCompensation(bool ReleaseQuota, bool ReleaseCooldown, string? WalletRefund)
    {
        public bool Required => ReleaseQuota || ReleaseCooldown || WalletRefund is not null;
    }

    private async Task<int> CompleteWithCompensationAsync(
        DbContext db,
        OutboxProcessor.Claimed item,
        OutboxProcessor.DispatchAttempt attempt,
        DispatchCompensation compensation
    )
    {
        var (affected, failure) = await TryCommitCompensatedDispatchAsync(db, item, attempt, compensation);
        if (failure is not null && IsTransactionConflict(failure))
        {
            (affected, failure) = await TryCommitCompensatedDispatchAsync(db, item, attempt, compensation);
        }

        if (failure is null)
        {
            return affected;
        }

        var (errorType, errorCode) = OutboxProcessor.DescribeFailure(failure);
        logger.LogError(
            "Outbox: compensação pendente para mensagem {Id}, empresa {OrganizationId} "
                + "(quota {ReleaseQuota}, reserva {ReleaseCooldown}, créditos {RefundCredits}, {ErrorType}, {ErrorCode}).",
            item.Id,
            item.OrganizationId,
            compensation.ReleaseQuota,
            compensation.ReleaseCooldown,
            compensation.WalletRefund is not null,
            errorType,
            errorCode
        );
        // The failed transaction has rolled back. Preserve the proven outcome under the same claim fence.
        await using var transaction = await db.Database.BeginTransactionAsync(CancellationToken.None);
        affected = await PersistDispatchAsync(db, item, attempt.Message);
        await transaction.CommitAsync(CancellationToken.None);
        return affected;
    }

    private async Task<(int Affected, Exception? Failure)> TryCommitCompensatedDispatchAsync(
        DbContext db,
        OutboxProcessor.Claimed item,
        OutboxProcessor.DispatchAttempt attempt,
        DispatchCompensation compensation
    )
    {
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(CancellationToken.None);
            var affected = await PersistDispatchAsync(db, item, attempt.Message);
            if (affected == 1)
            {
                try
                {
                    await ApplyInTransactionCompensationAsync(db, transaction, attempt, compensation);
                }
                catch (Exception ex) when (!IsTransactionConflict(ex))
                {
                    return (0, ex);
                }
            }

            await transaction.CommitAsync(CancellationToken.None);
            return (affected, null);
        }
        catch (Exception ex) when (IsTransactionConflict(ex))
        {
            // PostgreSQL rolled back the transaction. Retry both the claim fence and compensation.
            return (0, ex);
        }
    }

    private static bool IsTransactionConflict(Exception exception)
    {
        // EF can wrap PostgreSQL failures surfaced by ExecuteUpdateAsync.
        for (var cause = exception; cause is not null; cause = cause.InnerException)
        {
            if (
                cause is PostgresException
                {
                    SqlState: PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure
                }
            )
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<int> PersistUncompensatedDispatchAsync(
        DbContext db,
        OutboxProcessor.Claimed item,
        OutboxMessage message
    )
    {
        try
        {
            return await PersistDispatchAsync(db, item, message);
        }
        catch (Exception ex) when (IsTransactionConflict(ex))
        {
            return await PersistDispatchAsync(db, item, message);
        }
    }

    private static Task<int> PersistDispatchAsync(
        DbContext db,
        OutboxProcessor.Claimed item,
        OutboxMessage message
    )
    {
        return OutboxProcessor.PersistAsync(
            db,
            message,
            OutboxMessageStatus.Processing,
            CancellationToken.None,
            item.NextAttemptAt
        );
    }

    private async Task ApplyInTransactionCompensationAsync(
        DbContext db,
        IDbContextTransaction transaction,
        OutboxProcessor.DispatchAttempt attempt,
        DispatchCompensation compensation
    )
    {
        var message = attempt.Message;
        if (compensation.ReleaseQuota)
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

        if (compensation.ReleaseCooldown)
        {
            await RecipientGuard.ReleaseReservationAsync(db, configuration, message, CancellationToken.None);
        }

        if (
            compensation.WalletRefund is { } refund
            && attempt.Credits is SmsCreditService creditService
            && db.Database.GetDbConnection() is NpgsqlConnection connection
            && transaction.GetDbTransaction() is NpgsqlTransaction npgsqlTx
        )
        {
            var reason = refund.Trim();
            if (reason.Length > 200)
            {
                reason = reason[..200];
            }

            await creditService.RefundInTransactionAsync(
                connection,
                npgsqlTx,
                message.OrganizationId,
                message.Id,
                reason,
                CancellationToken.None
            );
        }
    }

    private async Task ApplyFencedCompensationAsync(
        OutboxProcessor.DispatchAttempt attempt,
        DispatchCompensation compensation
    )
    {
        if (attempt.ReleaseCooldownOnCommit && !compensation.ReleaseCooldown)
        {
            await TryReleaseCooldownAsync(attempt.Cooldown, attempt.Message);
        }

        if (attempt.RefundReason is { } refundReason && compensation.WalletRefund is null)
        {
            await TryRefundAsync(attempt.Credits, attempt.Message, refundReason);
        }
    }

    internal static void MarkNotAttempted(
        OutboxMessage message,
        string reason,
        DateTimeOffset now,
        DateTimeOffset? deadline,
        string? timeZone
    )
    {
        if (deadline is null || !OutboxProcessor.HasMandatorySmsDeadline(message))
        {
            message.MarkFailed(reason, now);
            return;
        }

        // The delay grows with total attempts. Proven retries preserve the separate bounded budget.
        var delay = TimeSpan.FromMinutes(Math.Pow(4, Math.Min(message.AttemptCount, 3)));
        var next = OutboxProcessor.WithinSendingWindow(now + delay, timeZone);
        if (next < deadline.Value)
        {
            message.MarkFailed(reason, now, next);
        }
        else
        {
            message.MarkRejected(RetryDeadlinePassed, now);
        }
    }

    private Task TrySettleAcceptedAsync(OutboxProcessor.Claimed item, OutboxProcessor.DispatchAttempt attempt)
    {
        var message = attempt.Message;
        return
            item.Channel == "sms"
            && message.Status == OutboxMessageStatus.Accepted
            && configuration is not SmsAccountConfiguration { ProviderBalance: true }
            ? walletRefunds.TrySettleWalletAsync(
                attempt.Credits,
                message.OrganizationId,
                message.Id,
                message.CreditsSpent
            )
            : Task.CompletedTask;
    }

    public Task TryRefundAsync(ISmsCredits credits, OutboxMessage message, string reason)
    {
        return configuration is SmsAccountConfiguration { ProviderBalance: true }
            ? Task.CompletedTask
            : walletRefunds.TryRefundWalletAsync(credits, message.OrganizationId, message.Id, reason);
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
            var (errorType, errorCode) = OutboxProcessor.DescribeFailure(ex);
            logger.LogError(
                "Outbox: libertação da reserva da mensagem {Id} falhou ({ErrorType}, {ErrorCode}).",
                message.Id,
                errorType,
                errorCode
            );
        }
    }
}
