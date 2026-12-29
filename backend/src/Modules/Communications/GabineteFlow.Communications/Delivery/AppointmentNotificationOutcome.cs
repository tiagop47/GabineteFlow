namespace GabineteFlow.Communications;

/// <summary>Outcome recorded by the notification planner during SaveChanges for one appointment change.</summary>
public sealed record PlannedNoticeOutcome(string? Channel, string Status, string? Reason = null)
{
    public const string ScheduledStatus = "scheduled";
    public const string NoneStatus = "none";

    public static PlannedNoticeOutcome Scheduled(string channel)
    {
        return new PlannedNoticeOutcome(channel, ScheduledStatus, null);
    }

    public static PlannedNoticeOutcome None(string? channel, string reason)
    {
        return new PlannedNoticeOutcome(channel, NoneStatus, reason);
    }
}

/// <summary>Scoped collector bridging SaveChanges notification planning and HTTP responses within one request.</summary>
public sealed class AppointmentNotificationOutcome
{
    private readonly Dictionary<(Guid AppointmentId, string Action), PlannedNoticeOutcome> outcomes = [];

    internal void Record(Guid appointmentId, AppointmentEvent @event, PlannedNoticeOutcome outcome)
    {
        if (@event is not (AppointmentEvent.Cancelled or AppointmentEvent.Rescheduled))
        {
            return;
        }

        outcomes[(appointmentId, EventKey(@event))] = outcome;
    }

    public PlannedNoticeOutcome? TakeCancelled(Guid appointmentId)
    {
        return Take(appointmentId, "cancelled");
    }

    public PlannedNoticeOutcome? TakeRescheduled(Guid appointmentId)
    {
        return Take(appointmentId, "rescheduled");
    }

    private PlannedNoticeOutcome? Take(Guid appointmentId, string action)
    {
        return outcomes.Remove((appointmentId, action), out var outcome) ? outcome : null;
    }

    private static string EventKey(AppointmentEvent @event)
    {
        return @event == AppointmentEvent.Cancelled ? "cancelled" : "rescheduled";
    }
}
