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
    DateTimeOffset EndsAt
);

public sealed record ApproveWaitlistSuggestion(Guid VacancyId, int Version);
