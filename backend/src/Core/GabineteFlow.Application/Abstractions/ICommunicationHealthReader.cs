namespace GabineteFlow.Application.Abstractions;

/// <summary>Narrow snapshot of communication health counters consumed by the operational Today dashboard.</summary>
public sealed record CommunicationAttentionCounts(
    int FailedLast24Hours,
    int OverdueMessages,
    int UnknownMessages
);

/// <summary>Application-owned port over the isolated Communications module for Today attention counts.</summary>
public interface ICommunicationHealthReader
{
    Task<CommunicationAttentionCounts> GetAttentionCountsAsync(Guid clinicId, CancellationToken ct);
}
