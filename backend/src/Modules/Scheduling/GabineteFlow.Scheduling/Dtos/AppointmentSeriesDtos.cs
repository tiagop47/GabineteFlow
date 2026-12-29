namespace GabineteFlow.Application.Dtos;

public sealed record PreviewAppointmentSeriesRequest(
    Guid PatientId,
    Guid ServiceId,
    Guid PractitionerId,
    IReadOnlyList<string> StartsAt,
    int? DurationMinutes = null
);

public sealed record AppointmentSeriesSlotPreview(
    int Index,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string Status,
    string? Reason
);

public sealed record AppointmentSeriesPreviewResponse(
    int DurationMinutes,
    decimal ExpectedPrice,
    bool CanCommit,
    IReadOnlyList<AppointmentSeriesSlotPreview> Slots
);

public sealed record ScheduleAppointmentSeriesRequest(
    Guid PatientId,
    Guid ServiceId,
    Guid PractitionerId,
    IReadOnlyList<string> StartsAt,
    int? DurationMinutes = null,
    decimal? ExpectedPrice = null,
    string? AdministrativeNotes = null
);

public sealed record CreatedAppointmentSeries(IReadOnlyList<AppointmentView> Appointments, bool Replayed);

public sealed record ScheduleAppointmentSeriesResponse(
    IReadOnlyList<AppointmentResponse> Appointments,
    bool Replayed
);
