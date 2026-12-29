using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Tests;

public sealed class EquipmentTests
{
    private static readonly DateTimeOffset Start = new(2032, 3, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Booking_copies_the_machine_of_the_service_and_keeps_it_when_the_service_changes()
    {
        var clinic = Guid.NewGuid();
        var machine = new Equipment(clinic, "Laser");
        var service = new Service(clinic, "Laser", 30, 40, equipmentId: machine.Id);
        var appointment = Appointment.Schedule(
            clinic,
            new Patient(clinic, "Paciente", Start),
            service,
            new Practitioner(clinic, "Profissional"),
            Start,
            null,
            null,
            null
        );

        service.Update("Laser", 30, 40, null, null);
        appointment.Reschedule(Start.AddHours(1), 30);

        Assert.Equal(machine.Id, appointment.EquipmentId);
        Assert.Null(service.EquipmentId);
    }

    [Fact]
    public void Service_without_machine_books_without_machine()
    {
        var clinic = Guid.NewGuid();
        var appointment = Appointment.Schedule(
            clinic,
            new Patient(clinic, "Paciente", Start),
            new Service(clinic, "Consulta", 30, 20),
            new Practitioner(clinic, "Profissional"),
            Start,
            null,
            null,
            null
        );

        Assert.Null(appointment.EquipmentId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Machine_requires_a_name(string name)
    {
        Assert.Throws<DomainException>(() => new Equipment(Guid.NewGuid(), name));
    }

    [Fact]
    public void Update_changes_state_and_version()
    {
        var machine = new Equipment(Guid.NewGuid(), "Laser");
        machine.Update(" Laser 2 ", false);

        Assert.False(machine.Active);
        Assert.Equal(2, machine.Version);
        Assert.Equal("Laser 2", machine.Name);
    }
}
