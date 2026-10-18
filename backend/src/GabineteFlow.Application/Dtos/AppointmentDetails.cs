using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Dtos;

public sealed record AppointmentContact(string? Phone, string? Email);

public sealed record AppointmentDetails(
    AppointmentView Appointment,
    XdEnrichment Xd,
    AppointmentContact? Contact = null,
    CashMovementView? Payment = null
);
