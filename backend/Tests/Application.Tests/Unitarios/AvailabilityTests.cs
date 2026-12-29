using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Availability;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class AvailabilityTests
{
    private static PractitionerAvailability Create(params WeeklyWindow[] windows)
    {
        return new PractitionerAvailability(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Europe/Lisbon",
            new AvailabilityDefinition(true, windows, [], 0)
        );
    }

    [Theory]
    [InlineData("2030-01-07T09:00:00Z", "2030-01-07T10:00:00Z", true)]
    [InlineData("2030-01-07T08:59:00Z", "2030-01-07T10:00:00Z", false)]
    [InlineData("2030-01-07T12:30:00Z", "2030-01-07T13:00:00Z", true)]
    [InlineData("2030-01-07T12:30:00Z", "2030-01-07T13:01:00Z", false)]
    [InlineData("2030-01-07T12:45:00Z", "2030-01-07T14:15:00Z", false)]
    [InlineData("2030-01-08T09:00:00Z", "2030-01-08T10:00:00Z", false)]
    [InlineData("2026-07-06T08:00:00Z", "2026-07-06T09:00:00Z", true)]
    public void Uses_local_hours_and_checks_entire_interval(string from, string to, bool allowed)
    {
        var schedule = Create(new WeeklyWindow(1, 9 * 60, 13 * 60), new WeeklyWindow(1, 14 * 60, 18 * 60));
        Assert.Equal(allowed, schedule.Allows(DateTimeOffset.Parse(from), DateTimeOffset.Parse(to)));
    }

    [Fact]
    public void Repeated_dst_hour_does_not_hide_a_closed_gap()
    {
        var schedule = Create(new WeeklyWindow(0, 60, 90));
        Assert.False(
            schedule.Allows(
                DateTimeOffset.Parse("2026-10-25T00:15:00Z"),
                DateTimeOffset.Parse("2026-10-25T01:15:00Z")
            )
        );
        Assert.True(
            schedule.Allows(
                DateTimeOffset.Parse("2026-10-25T01:00:00Z"),
                DateTimeOffset.Parse("2026-10-25T01:15:00Z")
            )
        );
    }

    [Fact]
    public void Adjacent_windows_allow_continuous_appointments_and_closed_dates_override_them()
    {
        var schedule = Create(new WeeklyWindow(1, 540, 600), new WeeklyWindow(1, 600, 660));
        var from = DateTimeOffset.Parse("2030-01-07T09:30:00Z");
        Assert.True(schedule.Allows(from, from.AddHours(1)));
        schedule.Apply(
            "Europe/Lisbon",
            new AvailabilityDefinition(true, schedule.Windows, [new DateOnly(2030, 1, 7)], 1)
        );
        Assert.False(schedule.Allows(from, from.AddHours(1)));
        Assert.Throws<StaleVersionException>(() =>
            schedule.Apply("Europe/Lisbon", new AvailabilityDefinition(false, [], [], 1))
        );
    }

    [Fact]
    public void Empty_enforced_schedule_closes_all_days_and_overlap_is_invalid()
    {
        var schedule = Create();
        var from = DateTimeOffset.Parse("2030-01-07T09:30:00Z");
        Assert.False(schedule.Allows(from, from.AddHours(1)));
        Assert.Throws<DomainException>(() =>
            Create(new WeeklyWindow(1, 540, 660), new WeeklyWindow(1, 600, 720))
        );
        Assert.Throws<DomainException>(() => Create(new WeeklyWindow(7, 540, 660)));
        Assert.Throws<DomainException>(() => Create(new WeeklyWindow(1, 600, 540)));
    }
}
