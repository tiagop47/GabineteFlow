namespace GabineteFlow.Application.Dtos;

/// <summary>Outcome of automatic client notification planning for a cancel or reschedule action.
/// Reports only what the notification planner actually decided; never contains contacts or content.</summary>
public sealed record AppointmentNotice(string? Channel, string Status, string? Reason = null);
