namespace GabineteFlow.Admin.Core.Credits;

/// <summary>Current SMS credit balance of one organization. Changes only through <see cref="SmsCreditService"/>,
/// always with a ledger entry in the same transaction.</summary>
public sealed class SmsWallet
{
    public Guid OrganizationId { get; private set; }
    public int Balance { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
}

public enum SmsLedgerKind
{
    /// <summary>Credits assigned by the platform operator.</summary>
    Credit,
    /// <summary>Credits withdrawn by the platform operator.</summary>
    Debit,
    /// <summary>Estimate taken before a send.</summary>
    Reserve,
    /// <summary>Reservation returned: the message certainly did not leave.</summary>
    Refund,
    /// <summary>Difference between the estimate and what the provider charged.</summary>
    Settle,
}

/// <summary>Immutable movement. (MessageId, Kind) is unique, so a reserve, refund or settlement happens once.</summary>
public sealed class SmsLedgerEntry
{
    public Guid Id { get; private set; }
    public Guid OrganizationId { get; private set; }
    public int Amount { get; private set; }
    public SmsLedgerKind Kind { get; private set; }
    public string Reason { get; private set; } = "";
    public Guid? MessageId { get; private set; }
    public string ActorId { get; private set; } = "";
    public int BalanceAfter { get; private set; }
    public DateTimeOffset At { get; private set; }
}
