using System.Text.Json.Serialization;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Dtos;

/// <summary>Contact of the caller's own unverified online request; never a shared or inferred patient.</summary>
public sealed record PortalOwnContact(string Name, string? Phone);

public enum PortalBookingStatus
{
    Pending,
    Proposed,
    Accepted,
    Cancelled,
    Expired,
    Completed,
    NoShow,
}

public sealed record PortalBookingRequest(
    Guid Id,
    DateTimeOffset StartsAt,
    string ServiceName,
    string PractitionerName,
    PortalBookingStatus Status,
    DateTimeOffset? EndsAt = null,
    Guid? ServiceId = null,
    Guid? PractitionerId = null,
    AppointmentProposalStatus ProposalStatus = AppointmentProposalStatus.None,
    int ProposalVersion = 0,
    DateTimeOffset? ProposedStartsAt = null,
    DateTimeOffset? ProposedEndsAt = null,
    DateTimeOffset? ProposalExpiresAt = null,
    PortalPreIntakeStatus PreIntakeStatus = PortalPreIntakeStatus.None
);

/// <summary>
///     Pre-intake state shown in the portal list; only Submitted and Revoked are ever reported
///     (Anonymized/Purged rows expose no portal state).
/// </summary>
public enum PortalPreIntakeStatus
{
    None,
    Submitted,
    Revoked,
}

public sealed record PortalBookingRequests(
    string TimeZone,
    IReadOnlyList<PortalBookingRequest> Items,
    bool HasMore,
    bool PreIntakeEnabled = false
);

/// <summary>
///     One usable session pack of a patient the portal owner is bound to. No prices, ledger
///     reasons or clinical data; ExpiringSoon marks packs expiring within 14 days.
/// </summary>
public sealed record PortalSessionPackView(
    Guid Id,
    string PackName,
    Guid? ServiceId,
    string? ServiceName,
    int TotalSessions,
    int RemainingSessions,
    DateTimeOffset? ExpiresAt,
    bool ExpiringSoon
);

/// <summary>
///     Patient-facing view of the clinical pre-intake of one own online request. Clinical fields are
///     populated only while Status is Submitted.
/// </summary>
public sealed record PortalPreIntakeView(
    Guid AppointmentId,
    string Status,
    string? MainReason,
    string? AllergiesOrContraindications,
    string? CurrentMedicationOrConditions,
    string? AdditionalNotes,
    DateTimeOffset? ConsentAcceptedAtUtc,
    string? ConsentVersion,
    DateTimeOffset? ConsentRevokedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    int Version,
    bool CanEdit,
    bool CanRevoke
);

public sealed record SavePortalPreIntakeRequest(
    string? MainReason,
    string? AllergiesOrContraindications,
    string? CurrentMedicationOrConditions,
    string? AdditionalNotes,
    bool ConsentAccepted,
    int Version
);

public sealed record RevokePortalPreIntakeRequest(int Version);
