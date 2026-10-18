namespace GabineteFlow.Scheduling.SmartScheduling.Matching;

// Instants already include an offset; the UI/repository resolves local recurring preferences.
public sealed record AvailabilityWindow(DateTimeOffset StartsAt, DateTimeOffset EndsAt);

public sealed record AppointmentVacancy(
    Guid OrganizationId,
    Guid ClinicId,
    Guid ServiceId,
    Guid PractitionerId,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt
);

public sealed record WaitlistCandidate(
    Guid EntryId,
    Guid OrganizationId,
    Guid PatientId,
    Guid ServiceId,
    int DurationMinutes,
    IReadOnlySet<Guid> AcceptedClinicIds,
    Guid? PreferredPractitionerId,
    IReadOnlyList<AvailabilityWindow> Availability,
    DateTimeOffset RequestedAt,
    bool Active = true
);

// A suggestion is neither a booking nor a reservation. No contact details are returned.
public sealed record WaitlistMatch(
    Guid EntryId,
    Guid PatientId,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt
);
