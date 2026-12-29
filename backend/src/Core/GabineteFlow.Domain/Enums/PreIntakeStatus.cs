namespace GabineteFlow.Domain.Enums;

/// <summary>
///     Lifecycle of a patient-submitted clinical pre-intake (RGPD art. 9). Only Submitted carries clinical
///     content; every other status keeps the row for traceability with the four clinical fields cleared.
/// </summary>
public enum PreIntakeStatus
{
    Submitted,
    Revoked,
    Anonymized,
    Purged,
}
