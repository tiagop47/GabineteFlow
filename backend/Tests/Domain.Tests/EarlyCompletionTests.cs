using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Tests;

public sealed class EarlyCompletionTests
{
    private static readonly DateTimeOffset Start = new(2030, 1, 7, 10, 0, 0, TimeSpan.Zero);

    private static Appointment Create()
    {
        var clinic = Guid.NewGuid();
        return Appointment.Schedule(
            clinic,
            new Patient(clinic, "Paciente", Start),
            new Service(clinic, "Consulta", 45, 35),
            new Practitioner(clinic, "Profissional"),
            Start,
            null,
            null,
            null
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Early_completion_releases_only_the_remaining_interval(bool confirmed)
    {
        var appointment = Create();
        if (confirmed)
        {
            appointment.Transition(AppointmentStatus.Confirmed, Start.AddMinutes(-5));
        }

        var version = appointment.Version;
        var now = Start.AddMinutes(12).AddSeconds(30).ToOffset(TimeSpan.FromHours(1));

        appointment.Transition(AppointmentStatus.Completed, now);

        Assert.Equal(Start, appointment.StartsAt);
        Assert.Equal(now.ToUniversalTime(), appointment.EndsAt);
        Assert.Equal(TimeSpan.Zero, appointment.EndsAt.Offset);
        Assert.Equal(AppointmentStatus.Completed, appointment.Status);
        Assert.Equal(version + 1, appointment.Version);
        Assert.Equal(35m, appointment.ExpectedPrice);
        Assert.False(appointment.PaymentRecorded);
    }

    [Theory]
    [InlineData(45)]
    [InlineData(90)]
    public void Completion_at_or_after_the_planned_end_does_not_extend_occupation(int minutes)
    {
        var appointment = Create();
        appointment.Transition(AppointmentStatus.Completed, Start.AddMinutes(minutes));
        Assert.Equal(Start.AddMinutes(45), appointment.EndsAt);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void Completion_requires_a_positive_elapsed_interval(int minutes)
    {
        var appointment = Create();
        Assert.Throws<DomainException>(() =>
            appointment.Transition(AppointmentStatus.Completed, Start.AddMinutes(minutes))
        );
        Assert.Equal(Start.AddMinutes(45), appointment.EndsAt);
        Assert.Equal(AppointmentStatus.Scheduled, appointment.Status);
        Assert.Equal(1, appointment.Version);
    }

    [Fact]
    public void Pending_online_request_cannot_release_time_by_completion()
    {
        var appointment = Create();
        appointment.MarkOnlineRequest(Start.AddHours(-1));
        Assert.Throws<DomainException>(() =>
            appointment.Transition(AppointmentStatus.Completed, Start.AddMinutes(10))
        );
        Assert.Equal(Start.AddMinutes(45), appointment.EndsAt);
        Assert.True(appointment.PendingApproval);
        Assert.Equal(1, appointment.Version);
    }

    [Theory]
    [InlineData(AppointmentStatus.Cancelled)]
    [InlineData(AppointmentStatus.NoShow)]
    [InlineData(AppointmentStatus.Completed)]
    public void Final_appointments_cannot_be_shortened_again(AppointmentStatus status)
    {
        var appointment = Create();
        appointment.Transition(status, Start.AddMinutes(10));
        var end = appointment.EndsAt;
        Assert.Throws<DomainException>(() =>
            appointment.Transition(AppointmentStatus.Completed, Start.AddMinutes(15))
        );
        Assert.Equal(end, appointment.EndsAt);
        Assert.Equal(2, appointment.Version);
    }
}
