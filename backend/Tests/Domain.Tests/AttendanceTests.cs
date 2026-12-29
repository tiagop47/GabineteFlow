using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Tests;

public sealed class AttendanceTests
{
    private static Appointment Create()
    {
        var clinic = Guid.NewGuid();
        var start = new DateTimeOffset(2030, 1, 7, 10, 0, 0, TimeSpan.Zero);
        return Appointment.Schedule(
            clinic,
            new Patient(clinic, "Cliente de teste", start),
            new Service(clinic, "ServiÃ§o", 45, 35),
            new Practitioner(clinic, "Profissional"),
            start,
            null,
            null,
            null
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Arrival_can_be_undone_before_service_without_changing_the_booking(bool confirmed)
    {
        var appointment = Create();
        if (confirmed)
        {
            appointment.Transition(AppointmentStatus.Confirmed, appointment.StartsAt);
        }

        var version = appointment.Version;
        var start = appointment.StartsAt;
        var end = appointment.EndsAt;
        var status = appointment.Status;
        appointment.RecordAttendance("Arrived");
        appointment.RecordAttendance("Expected");
        Assert.Equal("Expected", appointment.Attendance);
        Assert.Equal(version + 2, appointment.Version);
        Assert.Equal(start, appointment.StartsAt);
        Assert.Equal(end, appointment.EndsAt);
        Assert.Equal(status, appointment.Status);

        Assert.Throws<DomainException>(() => appointment.RecordAttendance("Expected"));
        Assert.Equal(version + 2, appointment.Version);

        appointment.RecordAttendance("Arrived");
        appointment.RecordAttendance("InService");

        Assert.Throws<DomainException>(() => appointment.RecordAttendance("Expected"));
        Assert.Equal("InService", appointment.Attendance);
        Assert.Equal(version + 4, appointment.Version);
    }

    [Theory]
    [InlineData(AppointmentStatus.Cancelled)]
    [InlineData(AppointmentStatus.NoShow)]
    [InlineData(AppointmentStatus.Completed)]
    public void Arrival_cannot_be_undone_after_final_state(AppointmentStatus status)
    {
        var appointment = Create();
        appointment.RecordAttendance("Arrived");
        appointment.Transition(status, appointment.EndsAt);
        var version = appointment.Version;
        Assert.Throws<DomainException>(() => appointment.RecordAttendance("Expected"));
        Assert.Equal("Arrived", appointment.Attendance);
        Assert.Equal(version, appointment.Version);
    }
}
