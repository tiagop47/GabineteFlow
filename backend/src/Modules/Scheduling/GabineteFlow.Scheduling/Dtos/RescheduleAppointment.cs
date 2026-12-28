namespace GabineteFlow.Application.Dtos;

public sealed record RescheduleAppointment(string StartsAt, int DurationMinutes, Guid? PractitionerId = null);
