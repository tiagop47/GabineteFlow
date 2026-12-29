using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Services;

internal static class OnlineBookingSlotHelper
{
    public static (DateTimeOffset Earliest, DateTimeOffset Latest) Window(
        OnlineBookingSettings settings,
        DateTimeOffset now
    ) => (now.AddHours(settings.MinNoticeHours), now.AddDays(settings.MaxDaysAhead));

    // Slots are offered on the quarter hour, so the first one after the notice window is not at an odd minute.
    // Next whole step at or after the instant, preserving the original offset.
    public static DateTimeOffset Align(DateTimeOffset value, int stepMinutes)
    {
        var floor = new DateTimeOffset(
            value.Year,
            value.Month,
            value.Day,
            value.Hour,
            value.Minute,
            0,
            value.Offset
        );
        var minutes = (stepMinutes - floor.Minute % stepMinutes) % stepMinutes;
        if (minutes == 0 && floor < value)
            minutes = stepMinutes;
        return floor.AddMinutes(minutes);
    }

    public static (DateTimeOffset Start, DateTimeOffset End) DayBounds(DateOnly day, TimeZoneInfo tz) =>
        (
            GabineteFlow.Domain.Rules.LocalDayStart(day, tz),
            GabineteFlow.Domain.Rules.LocalDayStart(day.AddDays(1), tz)
        );
}
