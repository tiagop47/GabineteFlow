namespace GabineteFlow.Api.Team;

public enum EmployeeOperation
{
    Session,
    Read,

    /// <summary>Read the whole team's agenda; only for employees the leader granted StaffPermissions.TeamAgenda.</summary>
    ReadTeamAgenda,
    ScheduleOwn,
    ManageOwn,

    /// <summary>Register a client's arrival for a colleague in the authorized workspace; no other transition.</summary>
    ReceiveClient,
    ReadOwnAvailability,

    /// <summary>Clinical records of the practitioner's own patients (read, add, edit own); scoped in PatientPrivacyService.</summary>
    OwnPatientsClinical,

    /// <summary>Create a patient record (e.g. from the shared booking editor modal).</summary>
    CreatePatient,
}

// Method-only metadata: a new action never inherits access from its controller.
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class EmployeeAccessAttribute(EmployeeOperation operation) : Attribute
{
    public EmployeeOperation Operation { get; } = operation;
}
