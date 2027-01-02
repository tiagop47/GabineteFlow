using System.Text.Json.Serialization;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Dtos;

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
