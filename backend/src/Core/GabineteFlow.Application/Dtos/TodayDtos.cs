using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Dtos;

/// <summary>
///     One clinic day for the "Hoje" screen: the agenda plus what needs a decision now.
///     Optional attention items only appear when the signed-in role and licensed modules allow them.
/// </summary>
public sealed record TodayView(
    DateOnly Date,
    string TimeZone,
    DateTimeOffset Now,
    TodayAgendaView Agenda,
    IReadOnlyList<TodayAttentionView> Attention,
    TodayExpiringPacks? ExpiringPacks = null
);

public sealed record TodayAgendaView(
    int Total,
    int PendingConfirmation,
    int Confirmed,
    int Completed,
    int Remaining,
    IReadOnlyList<TodayAppointmentView> Appointments
);

public sealed record TodayAppointmentView(
    Guid Id,
    string PatientName,
    string ServiceName,
    Guid PractitionerId,
    string PractitionerName,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    AppointmentStatus Status,
    string Attendance,
    bool HasPreIntake = false,
    bool PreIntakePending = false
);

public sealed record TodayExpiringPackItem(
    Guid PackId,
    Guid PatientId,
    string PatientName,
    int RemainingSessions,
    DateTimeOffset ExpiresAt,
    bool EmailFailed
);

public sealed record TodayExpiringPacks(int Count, IReadOnlyList<TodayExpiringPackItem> Items);

public sealed record TodayPreIntakeFlags(bool HasPreIntake, bool PreIntakePending);

/// <summary>
///     Stable kind codes: online-requests, appointments-to-confirm, communication-problems,
///     xd-contacts and cash-not-open. The frontend owns the Portuguese copy and destination.
/// </summary>
public sealed record TodayAttentionView(string Kind, int Count);
