namespace GabineteFlow.Domain.Entities;

/// <summary>
///     Cooperative distributed lease for XD customer/contact syncs per (OrganizationId, ConnectionId).
///     Held without keeping a database transaction or connection open across external XD MySQL calls.
/// </summary>
public sealed class XdSyncLease
{
    private XdSyncLease() { }

    public XdSyncLease(
        Guid organizationId,
        Guid connectionId,
        string ownerId,
        DateTimeOffset acquiredAt,
        DateTimeOffset expiresAt
    )
    {
        OrganizationId = Rules.Identifier(organizationId, "Organização");
        ConnectionId = Rules.Identifier(connectionId, "Ligação XD");
        Claim(ownerId, acquiredAt, expiresAt);
    }

    public Guid OrganizationId { get; private set; }
    public Guid ConnectionId { get; private set; }
    public string OwnerId { get; private set; } = "";
    public DateTimeOffset AcquiredAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }

    public void Claim(string ownerId, DateTimeOffset acquiredAt, DateTimeOffset expiresAt)
    {
        OwnerId = Rules.Text(ownerId, 100, "Detentor da sincronização");
        AcquiredAt = acquiredAt.ToUniversalTime();
        ExpiresAt = expiresAt.ToUniversalTime();
    }

    public void Release(DateTimeOffset at)
    {
        ExpiresAt = at.ToUniversalTime();
    }
}
