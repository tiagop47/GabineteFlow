using GabineteFlow.Infrastructure.Repositories;
using GabineteFlow.Scheduling.Availability;

namespace GabineteFlow.Infrastructure.Tests;

public sealed class EquipmentRepositoryLocalTimeTests
{
    private static double WindowMinutes(
        string zone,
        DateOnly day,
        int dayOfWeek,
        int startMinute,
        int endMinute,
        DateTimeOffset? throughUtc = null
    )
    {
        var tz = TimeZoneInfo.FindSystemTimeZoneById(zone);
        return EquipmentRepository.WindowMinutesForDay(
            day,
            tz,
            [
                new EquipmentRepository.ScheduleWindows(
                    tz,
                    [new WeeklyWindow(dayOfWeek, startMinute, endMinute)],
                    []
                ),
            ],
            throughUtc
        );
    }

    [Fact]
    public void Ambiguous_lisbon_fall_back_time_resolves_to_the_earliest_instant()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon");
        // 2026-10-25 01:30 occurs twice in Lisbon: 00:30Z (+01:00) and 01:30Z (+00:00).
        var result = EquipmentRepository.LocalToUtc(new DateTime(2026, 10, 25, 1, 30, 0), zone);
        Assert.Equal(new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero), result);
    }

    [Fact]
    public void Ambiguous_azores_fall_back_time_resolves_to_the_earliest_instant()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Atlantic/Azores");
        // 2026-10-25 00:30 occurs twice in the Azores: 00:30Z (+00:00) and 01:30Z (-01:00).
        var result = EquipmentRepository.LocalToUtc(new DateTime(2026, 10, 25, 0, 30, 0), zone);
        Assert.Equal(new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero), result);
    }

    [Fact]
    public void Invalid_lisbon_spring_forward_time_steps_forward_to_the_first_valid_minute()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon");
        // 2026-03-29 01:30 does not exist in Lisbon (clocks jump 01:00 -> 02:00 at 01:00 UTC).
        var result = EquipmentRepository.LocalToUtc(new DateTime(2026, 3, 29, 1, 30, 0), zone);
        Assert.Equal(new DateTimeOffset(2026, 3, 29, 1, 0, 0, TimeSpan.Zero), result);
    }

    [Theory]
    // 2026-10-25 is a Sunday; Lisbon repeats 01:00–02:00 local, so each window inside it
    // must count both passes: 15+15, 30+60 and 30+30 real elapsed minutes.
    [InlineData(105, 120, 30)] // 01:45–02:00
    [InlineData(90, 150, 90)] // 01:30–02:30
    [InlineData(60, 90, 60)] // 01:00–01:30
    public void Lisbon_fall_back_repeated_hour_counts_real_elapsed_minutes(
        int startMinute,
        int endMinute,
        double expected
    )
    {
        Assert.Equal(
            expected,
            WindowMinutes("Europe/Lisbon", new DateOnly(2026, 10, 25), 0, startMinute, endMinute)
        );
    }

    [Theory]
    // The Azores repeat 00:00–01:00 local on the same date.
    [InlineData(30, 60, 60)] // 00:30–01:00
    [InlineData(45, 60, 30)] // 00:45–01:00
    public void Azores_fall_back_repeated_hour_counts_real_elapsed_minutes(
        int startMinute,
        int endMinute,
        double expected
    )
    {
        Assert.Equal(
            expected,
            WindowMinutes("Atlantic/Azores", new DateOnly(2026, 10, 25), 0, startMinute, endMinute)
        );
    }

    [Fact]
    public void Lisbon_spring_forward_gap_contributes_zero_for_the_nonexistent_hour()
    {
        // 2026-03-29 is a Sunday; Lisbon skips 01:00–02:00 local entirely.
        Assert.Equal(0, WindowMinutes("Europe/Lisbon", new DateOnly(2026, 3, 29), 0, 60, 120));
    }

    [Theory]
    // UTC-day bounds: a regular day keeps one offset throughout, so exactly one maximal
    // segment; each DST transition day splits into exactly two.
    [InlineData("Europe/Lisbon", "2026-06-15", 1)]
    [InlineData("Atlantic/Azores", "2026-06-15", 1)]
    [InlineData("Europe/Lisbon", "2026-10-25", 2)] // fall back
    [InlineData("Europe/Lisbon", "2026-03-29", 2)] // spring forward
    [InlineData("Atlantic/Azores", "2026-10-25", 2)] // fall back
    [InlineData("Atlantic/Azores", "2026-03-29", 2)] // spring forward
    public void Constant_offset_segments_are_maximal_for_the_day(string zoneId, string day, int expected)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        var start = new DateTimeOffset(DateOnly.Parse(day).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var end = start.AddDays(1);
        var segments = EquipmentRepository.ConstantOffsetSegments(start, end, zone);
        Assert.Equal(expected, segments.Count);
        Assert.Equal(start, segments[0].Start);
        Assert.Equal(end, segments[^1].End);
        for (var i = 0; i < segments.Count; i++)
        {
            var (segStart, segEnd, offset) = segments[i];
            var middle = segStart + (segEnd - segStart) / 2;
            Assert.Equal(offset, zone.GetUtcOffset(middle));
            if (i > 0)
            {
                Assert.Equal(segments[i - 1].End, segStart);
                Assert.NotEqual(segments[i - 1].Offset, offset);
            }
        }
    }

    [Fact]
    public void Portal_cutoff_clips_inside_the_repeated_hour()
    {
        var zone = "Europe/Lisbon";
        var day = new DateOnly(2026, 10, 25);
        // 00:30–03:00 local spans the repeated hour: 90 minutes before 01:00Z plus the whole
        // second pass 01:00–03:00Z, 210 real minutes without a cutoff.
        Assert.Equal(210, WindowMinutes(zone, day, 0, 30, 180));
        // A portal cutoff at 01:30Z keeps the first pass and half of the second.
        Assert.Equal(
            120,
            WindowMinutes(zone, day, 0, 30, 180, new DateTimeOffset(2026, 10, 25, 1, 30, 0, TimeSpan.Zero))
        );
    }
}
