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
    public static DateTimeOffset Align(DateTimeOffset value, int stepMinutes)
    {
        var minutes = (stepMinutes - value.Minute % stepMinutes) % stepMinutes;
        return new DateTimeOffset(
            value.Year,
            value.Month,
            value.Day,
            value.Hour,
            value.Minute,
            0,
            value.Offset
        ).AddMinutes(minutes);
    }

    public static (DateTimeOffset Start, DateTimeOffset End) DayBounds(DateOnly day, TimeZoneInfo tz) =>
        (
            new DateTimeOffset(
                day.ToDateTime(TimeOnly.MinValue),
                tz.GetUtcOffset(day.ToDateTime(TimeOnly.MinValue))
            ),
            new DateTimeOffset(
                day.AddDays(1).ToDateTime(TimeOnly.MinValue),
                tz.GetUtcOffset(day.AddDays(1).ToDateTime(TimeOnly.MinValue))
            )
        );
}
