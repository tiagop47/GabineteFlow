using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Dtos;

public sealed record AppointmentContact(string? Phone, string? Email);

public abstract record AppointmentDetailsResponse;

public sealed record PersonalAppointmentDetails(
    PersonalAppointmentView Appointment,
    AppointmentContact? Contact,
    XdEnrichment Xd
) : AppointmentDetailsResponse;

public sealed record AppointmentDetails(
    AppointmentView Appointment,
    XdEnrichment Xd,
    AppointmentContact? Contact = null,
    CashMovementView? Payment = null
) : AppointmentDetailsResponse;
