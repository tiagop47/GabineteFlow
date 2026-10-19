namespace GabineteFlow.Communications;

/// <summary>What a provider call established. Accepted means queued by the provider, never confirmed delivered.
/// NotAttempted: nothing left our side (safe to try later). Rejected: the provider refused it (do not repeat).
/// Unknown: it may have been queued (timeout, ambiguous error) — reconcile before any new attempt.</summary>
public enum DeliveryOutcome { NotAttempted, Accepted, Rejected, Unknown }

public sealed record GatewayResult(
    DeliveryOutcome Outcome, string? MessageId = null, string? ErrorCode = null, int? CreditsSpent = null);

public sealed record SmsSubmission(Guid MessageId, string Recipient, string Content, string Sender);

public interface ISmsGateway
{
    Task<GatewayResult> SendAsync(SmsSubmission message, CancellationToken ct);

    /// <summary>Asks the provider whether a message with an unknown outcome was queued. Accepted when found,
    /// Rejected when the provider has no record of it, Unknown when it still cannot tell.</summary>
    Task<GatewayResult> ReconcileAsync(Guid messageId, CancellationToken ct);
}

public sealed record EmailSubmission(
    Guid MessageId, string Recipient, string? RecipientName, string Subject, string Text, string SenderName);

public interface IEmailGateway
{
    Task<GatewayResult> SendAsync(EmailSubmission message, CancellationToken ct);
}
