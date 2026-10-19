namespace GabineteFlow.Communications;

/// <summary>Persistent lock taken before any attempt: recipient/client per organization and channel within a minimum
/// interval, and each business event once. Written only by <see cref="RecipientGuard"/> (raw SQL with exclusion
/// constraints); mapped so migrations own the table. Platform table: no tenant RLS, contacts stored as HMAC.</summary>
internal sealed class CommunicationReservation
{
    public Guid Id { get; private set; }
    public Guid OrganizationId { get; private set; }
    public string Channel { get; private set; } = "";
    public string RecipientKey { get; private set; } = "";
    public string? ClientKey { get; private set; }
    public string EventKey { get; private set; } = "";
    public DateTimeOffset ReservedAt { get; private set; }
    public DateTimeOffset BlockedUntil { get; private set; }
}
