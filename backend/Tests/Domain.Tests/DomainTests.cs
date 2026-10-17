using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Tests;

public sealed class DomainTests
{
    private static Appointment Appointment(DateTimeOffset? start = null)
    {
        var clinic = Guid.NewGuid();
        return GabineteFlow.Domain.Entities.Appointment.Schedule(
            clinic,
            new(clinic, "Paciente", DateTimeOffset.UtcNow),
            new(clinic, "Serviço configurável", 45, 35),
            new(clinic, "Profissional"),
            start ?? DateTimeOffset.UtcNow.AddHours(-1),
            null,
            null,
            null
        );
    }

    [Fact]
    public void Completed_cannot_be_cancelled()
    {
        var appointment = Appointment();
        appointment.Transition(AppointmentStatus.Completed, DateTimeOffset.UtcNow);
        Assert.Throws<DomainException>(() =>
            appointment.Transition(AppointmentStatus.Cancelled, DateTimeOffset.UtcNow)
        );
    }

    [Theory]
    [InlineData(AppointmentStatus.Completed)]
    [InlineData(AppointmentStatus.NoShow)]
    public void Future_consultation_cannot_finish(AppointmentStatus state) =>
        Assert.Throws<DomainException>(() =>
            Appointment(DateTimeOffset.UtcNow.AddDays(1)).Transition(state, DateTimeOffset.UtcNow)
        );

    [Fact]
    public void Rebooking_requires_new_confirmation()
    {
        var appointment = Appointment();
        appointment.Transition(AppointmentStatus.Confirmed, DateTimeOffset.UtcNow);
        appointment.Reschedule(DateTimeOffset.UtcNow.AddDays(1), 30);
        Assert.Equal(AppointmentStatus.Scheduled, appointment.Status);
        Assert.Equal(3, appointment.Version);
    }

    [Fact]
    public void Cannot_mix_clinics() =>
        Assert.Throws<DomainException>(() =>
            GabineteFlow.Domain.Entities.Appointment.Schedule(
                Guid.NewGuid(),
                new(Guid.NewGuid(), "Paciente", DateTimeOffset.UtcNow),
                new(Guid.NewGuid(), "Serviço", 30, 20),
                new(Guid.NewGuid(), "Profissional"),
                DateTimeOffset.UtcNow,
                30,
                20,
                null
            )
        );

    [Theory]
    [InlineData(-1)]
    [InlineData(4)]
    [InlineData(481)]
    public void Invalid_duration_rejected(int minutes) =>
        Assert.Throws<DomainException>(() => Appointment().Reschedule(DateTimeOffset.UtcNow, minutes));
}
