using System.Text.Json.Serialization;
using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Dtos;

public sealed record AppointmentView(
    Guid Id,
    Guid PatientId,
    string PatientName,
    Guid ServiceId,
    string ServiceName,
    Guid PractitionerId,
    string PractitionerName,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    decimal ExpectedPrice,
    AppointmentStatus Status,
    int Version,
    string? AdministrativeNotes,
    string Attendance = "Expected",
    string Origin = "Staff",
    bool PendingApproval = false,
    bool ClinicalAccessAuthorized = false,
    bool PaymentRecorded = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AppointmentNotice? Notice = null,
    DateTimeOffset? RescheduleRequestedAt = null,
    string? RescheduleRequestNote = null,
    string? ConfirmationToken = null
) : AppointmentResponse;
