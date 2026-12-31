using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Scheduling;

/// <summary>A column of the agenda. Active: the profile takes new bookings. Linked: it belongs to a member of the
/// team (always true outside organization mode); an unlinked profile only shows its existing appointments.</summary>
public sealed record AgendaResource(Guid Id, string Name, bool Active, bool Linked = true);

public sealed record TeamAgendaItem(
    Guid Id,
    Guid PatientId,
    string PatientName,
    string? PatientPhone,
    Guid ServiceId,
    string ServiceName,
    Guid PractitionerId,
    string PractitionerName,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    AppointmentStatus Status,
    int Version,
    string Attendance,
    string Origin = "Staff",
    bool PendingApproval = false,
    DateTimeOffset? RescheduleRequestedAt = null,
    string? RescheduleRequestNote = null,
    string? ConfirmationToken = null
);

public sealed record TeamAgenda(
    IReadOnlyList<AgendaResource> Resources,
    IReadOnlyList<TeamAgendaItem> Appointments
);
