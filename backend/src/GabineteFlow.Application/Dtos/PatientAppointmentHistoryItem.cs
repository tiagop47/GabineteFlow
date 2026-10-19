namespace GabineteFlow.Application.Dtos;

public sealed record PatientAppointmentHistoryItem(
    Guid ClinicId,
    string ClinicName,
    AppointmentView Appointment
);
