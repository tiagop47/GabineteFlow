using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Scheduling;

public sealed record AgendaResource(Guid Id, string Name, bool Active);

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
    bool PendingApproval = false
);

public sealed record TeamAgenda(
    IReadOnlyList<AgendaResource> Resources,
    IReadOnlyList<TeamAgendaItem> Appointments
);
