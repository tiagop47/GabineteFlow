namespace GabineteFlow.Communications;

/// <summary>Current SMS credit balance of one organization. Changes only through the credits service,
/// always with a ledger entry in the same transaction. Platform table: no tenant RLS.</summary>
internal sealed class SmsWallet
{
    public Guid OrganizationId { get; private set; }
    public int Balance { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
}

/// <summary>Immutable movement. (MessageId, Kind) is unique, so a reserve, refund or settlement happens once.</summary>
internal sealed class SmsLedgerEntry
{
    public Guid Id { get; private set; }
    public Guid OrganizationId { get; private set; }
    public int Amount { get; private set; }
    public SmsLedgerKind Kind { get; private set; }
    public string Reason { get; private set; } = "";
    public Guid? MessageId { get; private set; }
    public Guid? RequestId { get; private set; }
    public string ActorId { get; private set; } = "";
    public int BalanceAfter { get; private set; }
    public DateTimeOffset At { get; private set; }
}
