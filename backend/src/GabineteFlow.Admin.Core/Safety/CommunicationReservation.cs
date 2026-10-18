namespace GabineteFlow.Admin.Core.Safety;

public sealed class CommunicationReservation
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
