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
