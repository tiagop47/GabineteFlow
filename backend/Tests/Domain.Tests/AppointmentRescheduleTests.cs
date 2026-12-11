using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Tests;

public sealed class AppointmentRescheduleTests
{
    private static readonly DateTimeOffset Now = new(2031, 4, 1, 9, 0, 0, TimeSpan.Zero);

    private static (
        Appointment Appointment,
        Guid ClinicId,
        Guid OrganizationId,
        Practitioner OriginalPractitioner,
        StaffMember OriginalStaff
    ) CreateBooking()
    {
        var orgId = Guid.NewGuid();
        var clinicId = Guid.NewGuid();
        var patient = new Patient(orgId, "Joana Silva", Now, phone: "+351912345678");
        var service = new Service(clinicId, "Massagem", 45, 35m);
        var practitioner = new Practitioner(clinicId, "Ana");
        var staff = new StaffMember(orgId, "user-ana", "Ana");
        var appointment = Appointment.Schedule(
            clinicId,
            patient,
            service,
            practitioner,
            Now.AddDays(2),
            null,
            null,
            null
        );
        appointment.AssignStaff(orgId, staff.Id);
        return (appointment, clinicId, orgId, practitioner, staff);
    }

    [Fact]
    public void Reschedule_changes_practitioner_and_updates_staff_assignment()
    {
        var (appointment, clinicId, orgId, _, _) = CreateBooking();
        var nextPractitioner = new Practitioner(clinicId, "Bruno");
        var nextStaff = new StaffMember(orgId, "user-bruno", "Bruno");
        var nextStart = Now.AddDays(3);

        appointment.Reschedule(nextStart, 60, nextPractitioner, nextStaff);

        Assert.Equal(nextPractitioner.Id, appointment.PractitionerId);
        Assert.Equal(orgId, appointment.StaffOrganizationId);
        Assert.Equal(nextStaff.Id, appointment.StaffMemberId);
        Assert.Equal(nextStart, appointment.StartsAt);
        Assert.Equal(nextStart.AddMinutes(60), appointment.EndsAt);
        Assert.Equal("Expected", appointment.Attendance);
        Assert.Equal(2, appointment.Version);
    }

    [Fact]
    public void Reschedule_to_unlinked_practitioner_clears_previous_staff_assignment()
    {
        var (appointment, clinicId, _, _, _) = CreateBooking();
        var unlinkedPractitioner = new Practitioner(clinicId, "Carla");

        appointment.Reschedule(Now.AddDays(3), 45, unlinkedPractitioner, staff: null);

        Assert.Equal(unlinkedPractitioner.Id, appointment.PractitionerId);
        Assert.Null(appointment.StaffOrganizationId);
        Assert.Null(appointment.StaffMemberId);
    }

    [Fact]
    public void Reschedule_rejects_practitioner_from_another_clinic()
    {
        var (appointment, _, orgId, _, _) = CreateBooking();
        var foreignPractitioner = new Practitioner(Guid.NewGuid(), "Outro Gabinete");
        var staff = new StaffMember(orgId, "user-other", "Outro");

        Assert.Throws<DomainException>(() =>
            appointment.Reschedule(Now.AddDays(3), 45, foreignPractitioner, staff)
        );
    }

    [Fact]
    public void Reschedule_rejects_inactive_practitioner()
    {
        var (appointment, clinicId, orgId, _, _) = CreateBooking();
        var inactivePractitioner = new Practitioner(clinicId, "Inativo");
        inactivePractitioner.Deactivate();
        var staff = new StaffMember(orgId, "user-inactive", "Inativo");

        Assert.Throws<DomainException>(() =>
            appointment.Reschedule(Now.AddDays(3), 45, inactivePractitioner, staff)
        );
    }

    [Fact]
    public void Reschedule_rejects_inactive_staff_member()
    {
        var (appointment, clinicId, orgId, _, _) = CreateBooking();
        var practitioner = new Practitioner(clinicId, "Bruno");
        var inactiveStaff = new StaffMember(orgId, "user-bruno", "Bruno");
        inactiveStaff.Change("Bruno", active: false, transferBufferMinutes: 0);

        Assert.Throws<ConflictException>(() =>
            appointment.Reschedule(Now.AddDays(3), 45, practitioner, inactiveStaff)
        );
    }

    [Fact]
    public void Reschedule_rejects_staff_from_another_organization()
    {
        var (appointment, clinicId, _, _, _) = CreateBooking();
        var practitioner = new Practitioner(clinicId, "Bruno");
        var foreignStaff = new StaffMember(Guid.NewGuid(), "user-foreign", "Bruno");

        Assert.Throws<DomainException>(() =>
            appointment.Reschedule(Now.AddDays(3), 45, practitioner, foreignStaff)
        );
    }
}
