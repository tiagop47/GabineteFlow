using System.Text.Json.Serialization;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Dtos;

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
