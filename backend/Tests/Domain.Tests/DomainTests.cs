using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Tests;

public sealed class DomainTests
{
    private static Appointment Appointment(DateTimeOffset? start = null)
    {
        var clinic = Guid.NewGuid();
        return Entities.Appointment.Schedule(
            clinic,
            new Patient(clinic, "Paciente", DateTimeOffset.UtcNow),
            new Service(clinic, "Serviço configurável", 45, 35),
            new Practitioner(clinic, "Profissional"),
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
    public void Future_consultation_cannot_finish(AppointmentStatus state)
    {
        Assert.Throws<DomainException>(() =>
            Appointment(DateTimeOffset.UtcNow.AddDays(1)).Transition(state, DateTimeOffset.UtcNow)
        );
    }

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
    public void Cannot_mix_clinics()
    {
        Assert.Throws<DomainException>(() =>
            Entities.Appointment.Schedule(
                Guid.NewGuid(),
                new Patient(Guid.NewGuid(), "Paciente", DateTimeOffset.UtcNow),
                new Service(Guid.NewGuid(), "Serviço", 30, 20),
                new Practitioner(Guid.NewGuid(), "Profissional"),
                DateTimeOffset.UtcNow,
                30,
                20,
                null
            )
        );
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(4)]
    [InlineData(481)]
    public void Invalid_duration_rejected(int minutes)
    {
        Assert.Throws<DomainException>(() => Appointment().Reschedule(DateTimeOffset.UtcNow, minutes));
    }

    [Fact]
    public void Free_appointment_can_be_settled()
    {
        var clinic = Guid.NewGuid();
        var appointment = Entities.Appointment.Schedule(
            clinic,
            new Patient(clinic, "Paciente", DateTimeOffset.UtcNow),
            new Service(clinic, "Consulta Gratuita", 30, 0),
            new Practitioner(clinic, "Profissional"),
            DateTimeOffset.UtcNow,
            30,
            0,
            null
        );

        appointment.SettleFree(DateTimeOffset.UtcNow);

        Assert.True(appointment.PaymentRecorded);
        Assert.Equal(2, appointment.Version);
    }

    [Fact]
    public void SettleFree_rejects_non_zero_price_or_duplicate_settlement()
    {
        var clinic = Guid.NewGuid();
        var paid = Entities.Appointment.Schedule(
            clinic,
            new Patient(clinic, "Paciente", DateTimeOffset.UtcNow),
            new Service(clinic, "Consulta Paga", 30, 25),
            new Practitioner(clinic, "Profissional"),
            DateTimeOffset.UtcNow,
            30,
            25,
            null
        );

        Assert.Throws<DomainException>(() => paid.SettleFree(DateTimeOffset.UtcNow));

        var free = Entities.Appointment.Schedule(
            clinic,
            new Patient(clinic, "Paciente", DateTimeOffset.UtcNow),
            new Service(clinic, "Consulta Gratuita", 30, 0),
            new Practitioner(clinic, "Profissional"),
            DateTimeOffset.UtcNow,
            30,
            0,
            null
        );

        free.SettleFree(DateTimeOffset.UtcNow);
        Assert.Throws<DomainException>(() => free.SettleFree(DateTimeOffset.UtcNow));
    }

    [Fact]
    public void SettleFree_rejects_cancelled_appointment()
    {
        var clinic = Guid.NewGuid();
        var appointment = Entities.Appointment.Schedule(
            clinic,
            new Patient(clinic, "Paciente", DateTimeOffset.UtcNow),
            new Service(clinic, "Consulta Gratuita", 30, 0),
            new Practitioner(clinic, "Profissional"),
            DateTimeOffset.UtcNow,
            30,
            0,
            null
        );

        appointment.Transition(AppointmentStatus.Cancelled, DateTimeOffset.UtcNow);
        Assert.Throws<DomainException>(() => appointment.SettleFree(DateTimeOffset.UtcNow));
    }
}
