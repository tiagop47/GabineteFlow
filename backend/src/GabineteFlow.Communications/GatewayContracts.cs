namespace GabineteFlow.Communications;

/// <summary>What a provider call established. Accepted means queued by the provider, never confirmed delivered.
/// NotAttempted: nothing left our side (safe to try later). Rejected: the provider refused it (do not repeat).
/// Unknown: it may have been queued (timeout, ambiguous error) — reconcile before any new attempt.</summary>
internal enum DeliveryOutcome
{
    NotAttempted,
    Accepted,
    Rejected,
    Unknown,
}

internal sealed record GatewayResult(
    DeliveryOutcome Outcome,
    string? MessageId = null,
    string? ErrorCode = null,
    int? CreditsSpent = null
);

internal sealed record SmsSubmission(Guid MessageId, string Recipient, string Content, string Sender);

internal interface ISmsGateway
{
    Task<GatewayResult> SendAsync(SmsSubmission message, CancellationToken ct);

    /// <summary>Asks the provider whether a message with an unknown outcome was queued. Accepted when found,
    /// Rejected only when the provider states it was not scheduled, Unknown otherwise (including no record yet).</summary>
    Task<GatewayResult> ReconcileAsync(Guid messageId, CancellationToken ct);
}

internal sealed record EmailSubmission(
    Guid MessageId,
    string Recipient,
    string? RecipientName,
    string Subject,
    string Text,
    string SenderName,
    Guid OrganizationId,
    string? Html = null
);

internal interface IEmailGateway
{
    Task<GatewayResult> SendAsync(EmailSubmission message, CancellationToken ct);
}
