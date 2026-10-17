using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Dtos;

public sealed record AppointmentDetails(AppointmentView Appointment, XdEnrichment Xd);
