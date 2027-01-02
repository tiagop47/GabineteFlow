using System.Text.Json.Serialization;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Dtos;

public sealed record OnlineBookingRequest(
    Guid ServiceId,
    Guid? PractitionerId,
    string StartsAt,
    string Name,
    string Phone,
    string? Email,
    bool Consent,
    /// <summary>Honeypot: hidden on the page, filled only by bots.</summary>
    string? Website = null
);

/// <summary>Reception queue item: what is needed to call the patient and accept or decline.</summary>
public sealed record PendingOnlineRequest(
    Guid Id,
    int Version,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    Guid PatientId,
    string PatientName,
    string? PatientPhone,
    string? PatientEmail,
    string ServiceName,
    string PractitionerName,
    IReadOnlyList<PossibleDuplicate>? PossibleDuplicates = null,
    bool CanProposeInPortal = false,
    AppointmentProposalStatus ProposalStatus = AppointmentProposalStatus.None,
    int ProposalVersion = 0,
    DateTimeOffset? ProposedStartsAt = null,
    DateTimeOffset? ProposedEndsAt = null,
    DateTimeOffset? ProposalExpiresAt = null
);

public sealed record PossibleDuplicate(Guid Id, string Name, string? Phone, string? Email);

public sealed record ApproveOnlineRequest(Guid? ExistingPatientId = null);

public sealed record ProposeOnlineRequest([property: JsonRequired] string StartsAt);

public sealed record RespondToBookingProposal([property: JsonRequired] int ProposalVersion);

public sealed record OnlineBookingReceipt(
    string Reference,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string ServiceName,
    string PractitionerName
);
