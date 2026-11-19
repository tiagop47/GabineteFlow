namespace GabineteFlow.Application.Dtos;

/// <summary>Module code licensed per organization in the Admin panel.</summary>
public static class OnlineBookingModule
{
    public const string Code = "OnlineBooking";
}

public sealed record OnlineBookingSettingsView(
    bool Enabled,
    string Slug,
    int MinNoticeHours,
    int MaxDaysAhead,
    IReadOnlyList<Guid> ServiceIds,
    string? Intro,
    int Version,
    string? PrivacyNotice = null
);

public sealed record SaveOnlineBookingSettings(
    bool Enabled,
    string Slug,
    int MinNoticeHours,
    int MaxDaysAhead,
    IReadOnlyList<Guid> ServiceIds,
    string? Intro,
    int Version,
    string? PrivacyNotice = null
);

/// <summary>Clinic and organization behind a public booking address. Resolved with system access only.</summary>
public sealed record PublicBookingTarget(Guid ClinicId, Guid OrganizationId);

public sealed record PublicService(Guid Id, string Name, int DurationMinutes);

public sealed record PublicPractitioner(Guid Id, string Name, string? ImageUrl = null);

public sealed record OnlineBookingReadiness(
    IReadOnlyList<PublicPractitioner> BookablePractitioners,
    IReadOnlyList<PublicPractitioner> UnavailablePractitioners
);

/// <summary>Everything the public page shows. Never patient data, prices or internal notes.</summary>
public sealed record PublicBookingPage(
    string ClinicName,
    string TimeZone,
    string? Intro,
    int MinNoticeHours,
    int MaxDaysAhead,
    IReadOnlyList<PublicService> Services,
    IReadOnlyList<PublicPractitioner> Practitioners,
    string? PrivacyNotice = null
);

public sealed record PublicBookingPrivacy(string? PrivacyNotice);

public sealed record PublicSlot(
    Guid PractitionerId,
    string PractitionerName,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt
);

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
    IReadOnlyList<PossibleDuplicate>? PossibleDuplicates = null
);

public sealed record PossibleDuplicate(Guid Id, string Name, string? Phone, string? Email);

public sealed record ApproveOnlineRequest(Guid? ExistingPatientId = null);

public sealed record OnlineBookingReceipt(
    string Reference,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string ServiceName,
    string PractitionerName
);

public enum PortalBookingStatus
{
    Pending,
    Accepted,
    Cancelled,
    Completed,
    NoShow,
}

public sealed record PortalBookingRequest(
    Guid Id,
    DateTimeOffset StartsAt,
    string ServiceName,
    string PractitionerName,
    PortalBookingStatus Status
);

public sealed record PortalBookingRequests(
    string TimeZone,
    IReadOnlyList<PortalBookingRequest> Items,
    bool HasMore
);
