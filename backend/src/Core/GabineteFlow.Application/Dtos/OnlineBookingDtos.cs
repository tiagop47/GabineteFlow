using System.Text.Json.Serialization;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;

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
    string? PrivacyNotice = null,
    bool PreIntakeEnabled = false
);

public sealed record SaveOnlineBookingSettings(
    bool Enabled,
    string Slug,
    int MinNoticeHours,
    int MaxDaysAhead,
    IReadOnlyList<Guid> ServiceIds,
    string? Intro,
    int Version,
    string? PrivacyNotice = null,
    bool? PreIntakeEnabled = null
);

/// <summary>Clinic and organization behind a public booking address. Resolved with system access only.</summary>
public sealed record PublicBookingTarget(Guid ClinicId, Guid OrganizationId)
{
    public string? ClinicName { get; init; }
}

/// <summary>Contact of the caller's own unverified online request; never a shared or inferred patient.</summary>
public sealed record PortalOwnContact(string Name, string? Phone);

public sealed record PublicHomeContent(
    string ClinicName,
    string TimeZone,
    string? Intro,
    PublicProfile? Profile,
    IReadOnlyList<PublicHomeService> Services,
    IReadOnlyList<PublicPractitioner> Team,
    IReadOnlyList<PublicHomeEquipment> Equipment,
    bool BookingEnabled = true,
    IReadOnlyList<PublicNewsItem>? News = null,
    bool HasCoverImage = false,
    IReadOnlySet<Guid>? EquipmentWithPhotos = null
);

public sealed record PublicService(Guid Id, string Name, int DurationMinutes, Guid? EquipmentId = null);

public sealed record PublicPractitioner(Guid Id, string Name, string? ImageUrl = null);

public sealed record ReadinessPractitioner(
    Guid Id,
    string Name,
    string? ImageUrl = null,
    bool HasPublishedPhoto = false
);

public sealed record OnlineBookingReadiness(
    IReadOnlyList<ReadinessPractitioner> BookablePractitioners,
    IReadOnlyList<ReadinessPractitioner> UnavailablePractitioners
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
    IReadOnlyList<PublicPractitioner>? Equipment = null,
    string? PrivacyNotice = null
);

public sealed record PublicBookingPrivacy(string? PrivacyNotice);

/// <summary>Public homepage content as the clinic edits it. Version 0 means never saved.</summary>
public sealed record PublicProfileView(
    string? Tagline,
    string? About,
    string? AddressLine,
    string? PostalCode,
    string? City,
    string? Phone,
    string? Email,
    string? OpeningHours,
    IReadOnlyList<string> Highlights,
    bool ShowServices,
    bool ShowTeam,
    bool ShowEquipment,
    bool ShowContacts,
    int Version,
    bool? PagePublished = null,
    bool HasCoverPhoto = false,
    bool ShowPrices = false
);

public sealed record SavePublicProfile(
    string? Tagline,
    string? About,
    string? AddressLine,
    string? PostalCode,
    string? City,
    string? Phone,
    string? Email,
    string? OpeningHours,
    IReadOnlyList<string>? Highlights,
    [property: JsonRequired] bool ShowServices,
    [property: JsonRequired] bool ShowTeam,
    [property: JsonRequired] bool ShowEquipment,
    [property: JsonRequired] bool ShowContacts,
    [property: JsonRequired] int Version,
    bool? PagePublished = null,
    bool ShowPrices = false
);

public sealed record PublicNewsView(
    Guid Id,
    string Title,
    string Body,
    PublicNewsStatus Status,
    DateTimeOffset? PublishedAt,
    int Version
);

public sealed record CreatePublicNews(string Title, string Body);

public sealed record UpdatePublicNews(string Title, string Body, [property: JsonRequired] int Version);

public sealed record ChangePublicNewsStatus([property: JsonRequired] int Version);

public sealed record PublicNewsItem(Guid Id, string Title, string Body, DateTimeOffset PublishedAt);

public sealed record PublicHomeContacts(
    string? AddressLine,
    string? PostalCode,
    string? City,
    string? Phone,
    string? Email,
    string? OpeningHours
);

/// <summary>Published, active service. Price is populated only when the clinic opts in via ShowPrices.</summary>
public sealed record PublicHomeService(
    Guid Id,
    string Name,
    int DurationMinutes,
    string? Description,
    string? Category,
    Guid? EquipmentId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Price = null
);

public sealed record PublicHomeEquipment(
    Guid Id,
    string Name,
    string? Description,
    string? ImageUrl = null,
    bool InMaintenance = false
);

/// <summary>
///     Anonymous homepage of one clinic. Hidden sections arrive empty (or null) from the server; never
///     prices, patients, appointments, notes, staff contacts or unpublished/inactive items.
/// </summary>
public sealed record PublicHomePage(
    string ClinicName,
    string Slug,
    string TimeZone,
    string? Tagline,
    string? About,
    string? Intro,
    PublicHomeContacts? Contacts,
    IReadOnlyList<string> Highlights,
    IReadOnlyList<PublicHomeService> Services,
    IReadOnlyList<PublicPractitioner> Team,
    IReadOnlyList<PublicHomeEquipment> Equipment,
    bool BookingAvailable,
    IReadOnlyList<PublicNewsItem>? News = null,
    bool BookingPaused = false,
    string? CoverImageUrl = null,
    /// <summary>True when at least one other published store of the same installation exists.</summary>
    bool HasOtherStores = false
);

/// <summary>
///     One published store of the installation chooser (/lojas). Only fields already public on
///     /g/:slug: never prices, patients, staff contacts or internal identifiers.
/// </summary>
public sealed record PublicStoreItem(
    string Slug,
    string Name,
    string? AddressLine,
    string? PostalCode,
    string? City,
    string? Phone,
    string? CoverImageUrl,
    bool BookingEnabled
);

public sealed record PublicStoreList(IReadOnlyList<PublicStoreItem> Stores);

/// <summary>Repository row of a published store; the service turns it into the public item.</summary>
public sealed record PublicStoreRow(
    Guid ClinicId,
    string Slug,
    string Name,
    string? AddressLine,
    string? PostalCode,
    string? City,
    string? Phone,
    bool HasCoverImage,
    bool BookingEnabled
);

public sealed record PublicSlot(
    Guid PractitionerId,
    string PractitionerName,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    Guid? EquipmentId = null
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

/// <summary>Estimated next free start per published machine. Never names, counts or appointment ids.</summary>
public sealed record PublicEquipmentAvailability(
    Guid EquipmentId,
    string Name,
    string? ImageUrl,
    bool InMaintenance,
    DateTimeOffset? NextFreeStartsAtUtc,
    Guid? ServiceId
);

public sealed record PublicCompanyHomePage(string CompanyName, IReadOnlyList<PublicHomePage> Zones);
