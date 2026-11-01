using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Dtos;

public abstract record AppointmentResponse;

public sealed record PersonalAppointmentView(
    Guid Id,
    Guid PatientId,
    string PatientName,
    Guid ServiceId,
    string ServiceName,
    Guid PractitionerId,
    string PractitionerName,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    AppointmentStatus Status,
    int Version,
    string Attendance,
    bool ClinicalAccessAuthorized,
    bool PaymentRecorded
) : AppointmentResponse;
