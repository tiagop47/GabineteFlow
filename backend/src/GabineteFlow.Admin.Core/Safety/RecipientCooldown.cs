using GabineteFlow.Communications;

namespace GabineteFlow.Admin.Core.Safety;

/// <summary>The communications module's cooldown, backed by the persistent recipient reservation.</summary>
public sealed class RecipientCooldown(CommunicationRecipientGuard guard) : IRecipientCooldown
{
    public Task<bool> TryReserveAsync(
        Guid organizationId,
        string channel,
        string recipient,
        string eventKey,
        string? clientId,
        CancellationToken ct
    ) => guard.TryReserveAsync(organizationId, channel, recipient, eventKey, clientId, ct);
}
