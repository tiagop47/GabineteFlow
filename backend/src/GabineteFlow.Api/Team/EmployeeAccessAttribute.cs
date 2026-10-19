namespace GabineteFlow.Api.Team;

public enum EmployeeOperation
{
    Session,
    Read,
    ScheduleOwn,
    ManageOwn,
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
