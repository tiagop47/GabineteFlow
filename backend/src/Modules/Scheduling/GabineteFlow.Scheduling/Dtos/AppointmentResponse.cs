using System.Text.Json.Serialization;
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
    bool PaymentRecorded,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AppointmentNotice? Notice = null,
    DateTimeOffset? RescheduleRequestedAt = null,
    string? RescheduleRequestNote = null
) : AppointmentResponse;
