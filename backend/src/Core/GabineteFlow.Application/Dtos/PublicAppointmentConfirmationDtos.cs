namespace GabineteFlow.Application.Dtos;

public sealed record PublicAppointmentConfirmationView(
    string ClinicName,
    string ServiceName,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string TimeZone,
    string Status,
    bool CanConfirm,
    bool CanRequestReschedule,
    bool RescheduleRequested,
    DateTimeOffset? RescheduleRequestedAt,
    string? RescheduleRequestNote
);

public sealed record PublicAppointmentConfirmationActionResponse(
    PublicAppointmentConfirmationView Appointment,
    bool AlreadyApplied
);

public sealed record PublicAppointmentConfirmationActionResult(
    PublicAppointmentConfirmationActionResponse Response,
    bool IdempotencyReplayed
);

public sealed record RequestAppointmentRescheduleRequest(string? Note = null);
