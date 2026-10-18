namespace GabineteFlow.Scheduling.Abstractions;

// Scoped and populated by trusted server authorization, never from request parameters.
public sealed class AgendaAccessContext
{
    public bool OwnAgendaOnly { get; set; }
    public Guid? PractitionerId { get; set; }
    public Guid? StaffMemberId { get; set; }
}
