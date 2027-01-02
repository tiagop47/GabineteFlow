using System.Text.Json.Serialization;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Dtos;

/// <summary>Clinic and organization behind a public booking address. Resolved with system access only.</summary>
public sealed record PublicBookingTarget(Guid ClinicId, Guid OrganizationId)
{
    public string? ClinicName { get; init; }
}

public sealed record PublicService(Guid Id, string Name, int DurationMinutes, Guid? EquipmentId = null);

public sealed record PublicPractitioner(Guid Id, string Name, string? ImageUrl = null);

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

public sealed record PublicSlot(
    Guid PractitionerId,
    string PractitionerName,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    Guid? EquipmentId = null
);
