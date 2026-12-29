using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed partial class BusinessRuleSecurityTests
{
    [PostgresFact]
    public async Task A_deactivated_employee_can_return_but_a_removed_employee_cannot()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader);
        var path = $"/api/team/members/{employee.Member.Id}";
        using var deactivated = await Send(
            leader,
            HttpMethod.Put,
            path,
            new UpdateTeamMember("Employee", false, 0, employee.Member.Version)
        );
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);
        var inactive = (await deactivated.Content.ReadFromJsonAsync<TeamMemberView>())!;
        using var reactivated = await Send(
            leader,
            HttpMethod.Put,
            path,
            new UpdateTeamMember("Employee", true, 0, inactive.Version)
        );
        Assert.Equal(HttpStatusCode.OK, reactivated.StatusCode);
        var active = (await reactivated.Content.ReadFromJsonAsync<TeamMemberView>())!;
        Assert.True(active.Active);

        using var removed = await Send(leader, HttpMethod.Delete, path);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        var members = await leader.GetFromJsonAsync<PagedResult<TeamMemberView>>(
            "/api/team/members?active=false"
        );
        var historical = Assert.Single(members!.Items, x => x.Id == employee.Member.Id);
        Assert.False(historical.Active);
        using var rejected = await Send(
            leader,
            HttpMethod.Put,
            path,
            new UpdateTeamMember("Employee", true, 0, historical.Version)
        );
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(
            await db.StaffMembers.Where(x => x.Id == historical.Id).Select(x => x.Active).SingleAsync()
        );
    }

    [PostgresFact]
    public async Task Travel_changes_ignore_machine_only_bookings_and_pending_requests_but_check_accepted_visits()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader);
        using var assignment = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}/assignments/{world.SecondClinic}",
            new AssignTeamMember("Practitioner")
        );
        Assert.Equal(HttpStatusCode.OK, assignment.StatusCode);
        var member = (await assignment.Content.ReadFromJsonAsync<TeamMemberView>())!;
        var secondProfile = Assert
            .Single(member.Assignments, x => x.EstablishmentId == world.SecondClinic)
            .PractitionerId!.Value;
        var start = DateTimeOffset.UtcNow.AddDays(2);
        await SeedTeamBooking(world.Clinic, employee.Practitioner, start, member.Id);
        await SeedTeamBooking(
            world.SecondClinic,
            secondProfile,
            start.AddMinutes(10),
            member.Id,
            machineOnly: true
        );
        await SeedTeamBooking(
            world.SecondClinic,
            secondProfile,
            start.AddMinutes(20),
            member.Id,
            pending: true
        );

        var path = $"/api/team/members/{member.Id}";
        using var changed = await Send(
            leader,
            HttpMethod.Put,
            path,
            new UpdateTeamMember("Employee", true, 20, member.Version)
        );
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var updated = (await changed.Content.ReadFromJsonAsync<TeamMemberView>())!;
        Assert.Equal(20, updated.TransferBufferMinutes);

        await SeedTeamBooking(world.SecondClinic, secondProfile, start.AddMinutes(70), member.Id);
        using var conflict = await Send(
            leader,
            HttpMethod.Put,
            path,
            new UpdateTeamMember("Employee", true, 30, updated.Version)
        );
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
    }

    [PostgresFact]
    public async Task Historical_appointment_can_be_updated_but_cannot_be_moved_to_an_inactive_employee()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader);
        var booking = await SeedTeamBooking(
            world.Clinic,
            employee.Practitioner,
            DateTimeOffset.UtcNow.AddDays(-1),
            employee.Member.Id
        );
        using var deactivated = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}",
            new UpdateTeamMember("Employee", false, 0, employee.Member.Version)
        );
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);

        var path = $"/api/appointments/{booking.Id}";
        using var arrived = await Send(leader, HttpMethod.Post, $"{path}/arrival", version: booking.Version);
        Assert.Equal(HttpStatusCode.OK, arrived.StatusCode);
        Assert.Equal(
            "Arrived",
            (await arrived.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("attendance").GetString()
        );
        using var confirmed = await Send(
            leader,
            HttpMethod.Post,
            $"{path}/confirm",
            version: booking.Version + 1
        );
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        using var settled = await Send(
            leader,
            HttpMethod.Post,
            $"{path}/settle-free",
            version: booking.Version + 2
        );
        Assert.Equal(HttpStatusCode.OK, settled.StatusCode);
        Assert.True(
            (await settled.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("paymentRecorded")
                .GetBoolean()
        );
        using var moved = await Send(
            leader,
            HttpMethod.Post,
            $"{path}/reschedule",
            new { startsAt = DateTimeOffset.UtcNow.AddDays(1), durationMinutes = 45 },
            version: booking.Version + 3
        );
        Assert.Equal(HttpStatusCode.Conflict, moved.StatusCode);
    }

    [PostgresFact]
    public async Task A_pending_online_request_can_follow_a_new_agenda_assignment_despite_overlapping_a_visit()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader);
        var start = DateTimeOffset.UtcNow.AddDays(2);
        await SeedTeamBooking(world.Clinic, employee.Practitioner, start, employee.Member.Id);
        var pending = await SeedTeamBooking(world.SecondClinic, null, start, null, pending: true);

        using var assigned = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}/assignments/{world.SecondClinic}",
            new AssignTeamMember("Practitioner", pending.PractitionerId)
        );
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var persisted = await db.Appointments.SingleAsync(x => x.Id == pending.Id);
        Assert.Equal(employee.Member.Id, persisted.StaffMemberId);
        Assert.True(persisted.PendingApproval);
    }

    [PostgresFact]
    public async Task First_slots_apply_travel_and_machine_cleanup_independently()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader, transfer: 15);
        using var assignment = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}/assignments/{world.SecondClinic}",
            new AssignTeamMember("Practitioner")
        );
        Assert.Equal(HttpStatusCode.OK, assignment.StatusCode);
        var member = (await assignment.Content.ReadFromJsonAsync<TeamMemberView>())!;
        var other = member.Assignments.Single(x => x.EstablishmentId == world.SecondClinic).PractitionerId;
        var start = new DateTimeOffset(2032, 4, 5, 9, 0, 0, TimeSpan.Zero);
        await SeedTeamBooking(world.SecondClinic, other!.Value, start, member.Id);
        var booked = await SeedTeamBooking(
            world.Clinic,
            null,
            start.AddMinutes(20),
            null,
            machineOnly: true,
            cleanup: 5
        );
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var free = new Equipment(world.Clinic, "Livre");
        var attended = new Service(world.Clinic, "Assistido", 20, 10, equipmentId: free.Id);
        var unattended = new Service(
            world.Clinic,
            "Autónomo",
            20,
            10,
            equipmentId: free.Id,
            occupiesPractitioner: false
        );
        var cleaning = new Service(
            world.Clinic,
            "Limpeza",
            20,
            10,
            equipmentId: booked.EquipmentId,
            occupiesPractitioner: false
        );
        db.AddRange(free, attended, unattended, cleaning);
        await db.SaveChangesAsync();

        var slots = await new SlotRepository(db, new AgendaAccessContext()).FirstByServiceAsync(
            world.Clinic,
            [employee.Practitioner],
            [attended.Id, unattended.Id, cleaning.Id],
            start,
            start.AddHours(2),
            5,
            default
        );
        Assert.Equal(start.AddMinutes(60), slots[attended.Id].StartsAt);
        Assert.Equal(start, slots[unattended.Id].StartsAt);
        // A 20-minute gap cannot fit 20 minutes plus cleanup. The existing session ends at 10:05.
        Assert.Equal(start.AddMinutes(70), slots[cleaning.Id].StartsAt);
    }

    private async Task<Appointment> SeedTeamBooking(
        Guid clinic,
        Guid? profileId,
        DateTimeOffset start,
        Guid? staffId,
        bool pending = false,
        bool machineOnly = false,
        int cleanup = 0
    )
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == clinic)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var patient = new Patient(organization, "Synthetic patient", DateTimeOffset.UtcNow);
        var practitioner = profileId is Guid id
            ? await db.Practitioners.SingleAsync(x => x.ClinicId == clinic && x.Id == id)
            : db.Practitioners.Add(new Practitioner(clinic, "Available profile")).Entity;
        var equipmentId = machineOnly
            ? db.Equipment.Add(new Equipment(clinic, "Synthetic machine", cleanupMinutes: cleanup)).Entity.Id
            : (Guid?)null;
        var service = new Service(
            clinic,
            "Synthetic service",
            45,
            0,
            equipmentId: equipmentId,
            occupiesPractitioner: !machineOnly
        );
        var appointment = Appointment.Schedule(
            clinic,
            patient,
            service,
            practitioner,
            start,
            null,
            null,
            null
        );
        if (machineOnly)
            appointment.SetEquipmentCleanup(cleanup);
        if (staffId is Guid member)
            appointment.AssignStaff(organization, member);
        if (pending)
            appointment.MarkOnlineRequest();
        db.AddRange(patient, service, appointment);
        await db.SaveChangesAsync();
        return appointment;
    }
}
