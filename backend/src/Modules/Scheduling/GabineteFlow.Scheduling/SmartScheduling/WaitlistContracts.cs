using System.Text.Json.Serialization;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Scheduling.SmartScheduling;

public sealed record AddWaitlistEntry(
    Guid PatientId,
    Guid ServiceId,
    Guid? PreferredPractitionerId,
    string EarliestStart,
    string LatestEnd
);

public sealed record WaitlistEntryView(
    Guid Id,
    Guid PatientId,
    string PatientName,
    string? PatientPhone,
    Guid ServiceId,
    string ServiceName,
    Guid? PreferredPractitionerId,
    string? PreferredPractitionerName,
    DateTimeOffset EarliestStart,
    DateTimeOffset LatestEnd,
    DateTimeOffset RequestedAt,
    string Status,
    int Version,
    Guid? AppointmentId
);

public sealed record VacancyView(
    Guid Id,
    string ServiceName,
    string PractitionerName,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt
);

public sealed record WaitlistSuggestion(
    Guid EntryId,
    int Version,
    string PatientName,
    string? PatientPhone,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    Guid ServiceId,
    Guid PractitionerId,
    Guid? EquipmentId,
    string? PatientEmail = null,
    WaitlistOfferSummaryView? ActiveOffer = null
);

public sealed record WaitlistOfferSummaryView(
    Guid Id,
    Guid WaitlistEntryId,
    Guid? VacancyId,
    Guid ServiceId,
    string ServiceName,
    Guid PractitionerId,
    string PractitionerName,
    Guid? EquipmentId,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset? ClaimedAtUtc,
    DateTimeOffset? DeclinedAtUtc,
    Guid? AppointmentId,
    string EmailDeliveryStatus,
    DateTimeOffset? EmailSentAtUtc,
    string? PublicToken
);

public sealed record CreateWaitlistOfferRequest(
    Guid VacancyId,
    int Version,
    [property: JsonRequired] DateTimeOffset StartsAt,
    [property: JsonRequired] DateTimeOffset EndsAt,
    [property: JsonRequired] Guid ServiceId,
    [property: JsonRequired] Guid PractitionerId,
    [property: JsonRequired] Guid? EquipmentId,
    bool SendEmail = true,
    int? ExpiresInMinutes = null
)
{
    public ApproveWaitlistSuggestion Selection() =>
        new(VacancyId, Version, StartsAt, EndsAt, ServiceId, PractitionerId, EquipmentId);
}

public sealed record ApproveWaitlistSuggestion(
    Guid VacancyId,
    int Version,
    [property: JsonRequired] DateTimeOffset StartsAt,
    [property: JsonRequired] DateTimeOffset EndsAt,
    [property: JsonRequired] Guid ServiceId,
    [property: JsonRequired] Guid PractitionerId,
    [property: JsonRequired] Guid? EquipmentId
)
{
    public void EnsureMatches(
        DateTimeOffset startsAt,
        DateTimeOffset endsAt,
        Guid serviceId,
        Guid practitionerId,
        Guid? equipmentId
    )
    {
        if (
            StartsAt != startsAt
            || EndsAt != endsAt
            || ServiceId != serviceId
            || PractitionerId != practitionerId
            || EquipmentId != equipmentId
        )
        {
            throw new ConflictException("A sugestão mudou. Atualize as vagas e confirme o novo horário.");
        }
    }
}
