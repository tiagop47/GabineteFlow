namespace GabineteFlow.Communications;

// Platform rows of the send safeguards. Written with raw SQL on the module's own connections (autocommit);
// mapped only so the application migrations own the tables and retention can clean them.

/// <summary>What one organization (or the whole platform, <see cref="Guid.Empty"/>) used of a channel on a UTC day.
/// SMS counts credits, email counts messages.</summary>
internal sealed class SendQuota
{
    public Guid Scope { get; private set; }
    public string Channel { get; private set; } = string.Empty;
    public DateOnly Day { get; private set; }
    public int Used { get; private set; }
}

/// <summary>A message already counted in the quotas: retries of the same message never count twice.</summary>
internal sealed class SendQuotaUsage
{
    public Guid MessageId { get; private set; }
    public DateOnly Day { get; private set; }
    public int? Units { get; private set; }
}

/// <summary>Consecutive failures of a provider and, when they pile up, until when nothing is sent to it.</summary>
internal sealed class ProviderHealth
{
    public string Channel { get; private set; } = string.Empty;
    public int ConsecutiveFailures { get; private set; }
    public DateTimeOffset? OpenUntil { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
}
