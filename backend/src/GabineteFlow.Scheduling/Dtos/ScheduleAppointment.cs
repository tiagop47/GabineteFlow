namespace GabineteFlow.Application.Dtos;

public sealed record ScheduleAppointment(
    Guid PatientId,
    Guid ServiceId,
    Guid PractitionerId,
    string StartsAt,
    int? DurationMinutes = null,
    decimal? ExpectedPrice = null,
    string? AdministrativeNotes = null
);
