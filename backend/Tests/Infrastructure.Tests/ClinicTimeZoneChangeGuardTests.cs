using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Services;

namespace GabineteFlow.Infrastructure.Tests;

public sealed class ClinicTimeZoneChangeGuardTests
{
    [Fact]
    public void Changing_time_zone_is_allowed_when_clinic_has_no_schedules_nor_future_appointments()
    {
        ClinicTimeZoneChangeGuard.EnsureAllowed(
            "Europe/Lisbon",
            "Atlantic/Azores",
            hasSchedules: false,
            hasFutureAppointments: false
        );
    }

    [Fact]
    public void Keeping_same_time_zone_is_allowed_even_with_schedules_and_future_appointments()
    {
        ClinicTimeZoneChangeGuard.EnsureAllowed(
            "Europe/Lisbon",
            "Europe/Lisbon",
            hasSchedules: true,
            hasFutureAppointments: true
        );
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Changing_time_zone_is_rejected_with_conflict_when_schedules_or_future_appointments_exist(
        bool hasSchedules,
        bool hasFutureAppointments
    )
    {
        var error = Assert.Throws<ConflictException>(() =>
            ClinicTimeZoneChangeGuard.EnsureAllowed(
                "Europe/Lisbon",
                "Atlantic/Azores",
                hasSchedules,
                hasFutureAppointments
            )
        );
        Assert.Equal(ClinicTimeZoneChangeGuard.BlockedMessage, error.Message);
        Assert.Contains("suporte", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(error.Code);
    }

    [Theory]
    [InlineData(AppointmentStatus.Scheduled, 60, true)]
    [InlineData(AppointmentStatus.Confirmed, 1, true)]
    [InlineData(AppointmentStatus.Scheduled, 0, false)]
    [InlineData(AppointmentStatus.Confirmed, -30, false)]
    [InlineData(AppointmentStatus.Cancelled, 60, false)]
    [InlineData(AppointmentStatus.Completed, 60, false)]
    [InlineData(AppointmentStatus.NoShow, 60, false)]
    public void Only_active_future_appointments_block_time_zone_change(
        AppointmentStatus status,
        int endOffsetMinutes,
        bool expectedBlocking
    )
    {
        var now = new DateTimeOffset(2030, 5, 1, 10, 0, 0, TimeSpan.Zero);
        Assert.Equal(
            expectedBlocking,
            ClinicTimeZoneChangeGuard.IsFutureBlockingAppointment(
                status,
                now.AddMinutes(endOffsetMinutes),
                now
            )
        );
    }
}
