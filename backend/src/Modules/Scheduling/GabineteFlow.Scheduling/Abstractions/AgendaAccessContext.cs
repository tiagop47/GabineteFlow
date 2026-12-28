namespace GabineteFlow.Scheduling.Abstractions;

// Scoped and populated by trusted server authorization, never from request parameters.
public sealed class AgendaAccessContext
{
    public bool OwnAgendaOnly { get; set; }
    public Guid? PractitionerId { get; set; }
    public Guid? StaffMemberId { get; set; }

    /// <summary>Team board limited to the employee's own appointments plus colleagues' ones billed in XD.</summary>
    public bool TeamBoardBilledOnly { get; set; }
}
