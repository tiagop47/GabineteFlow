using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Dtos;

public sealed record CreatedAppointment(AppointmentView Appointment, bool Replayed);
