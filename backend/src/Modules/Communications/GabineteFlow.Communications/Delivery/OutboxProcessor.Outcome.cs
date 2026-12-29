using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Communications;

/// <summary>Delegates delivery outcome handling and compensation to <see cref="OutboxOutcomeRecorder"/>.</summary>
internal sealed partial class OutboxProcessor
{
    private OutboxOutcomeRecorder? outcomeRecorder;

    private OutboxOutcomeRecorder OutcomeRecorder =>
        outcomeRecorder ??= new OutboxOutcomeRecorder(clock, configuration, walletRefunds, logger);

    private Task ApplyOutcomeAsync(
        DispatchAttempt attempt,
        DispatchContext context,
        GatewayResult result,
        bool sms,
        int reserved
    )
    {
        return OutcomeRecorder.ApplyOutcomeAsync(attempt, context, result, sms, reserved);
    }

    private void HandleBeforeSendFailure(DispatchAttempt attempt, Exception ex, CancellationToken ct)
    {
        OutcomeRecorder.HandleBeforeSendFailure(attempt, ex, ct);
    }

    private void HandleAfterSendFailure(OutboxMessage message, Exception ex)
    {
        OutcomeRecorder.HandleAfterSendFailure(message, ex);
    }

    private Task CompleteDispatchAsync(DbContext db, Claimed item, DispatchAttempt attempt, bool attempted)
    {
        return OutcomeRecorder.CompleteDispatchAsync(db, item, attempt, attempted);
    }

    private Task TryRefundAsync(ISmsCredits credits, OutboxMessage message, string reason)
    {
        return OutcomeRecorder.TryRefundAsync(credits, message, reason);
    }

    internal static void MarkNotAttempted(
        OutboxMessage message,
        string reason,
        DateTimeOffset now,
        DateTimeOffset? deadline,
        string? timeZone
    )
    {
        OutboxOutcomeRecorder.MarkNotAttempted(message, reason, now, deadline, timeZone);
    }
}
