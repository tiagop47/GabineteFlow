using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed partial class TeamAndOwnAgendaTests
{
    [PostgresFact]
    public async Task Creating_reception_or_admin_member_assigns_role_without_creating_agenda_profile()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);

        var receptionUsername = $"recep-{Guid.NewGuid():N}"[..18];
        using var createdReception = await Send(
            leader,
            HttpMethod.Post,
            "/api/team/members",
            new CreateTeamMember(
                "Rita Receção",
                receptionUsername,
                fixture.Password,
                EstablishmentId: world.Clinic,
                Role: "Reception"
            )
        );
        Assert.Equal(HttpStatusCode.Created, createdReception.StatusCode);
        var receptionMember = await createdReception.Content.ReadFromJsonAsync<TeamMemberView>();
        var assignment = Assert.Single(receptionMember!.Assignments);
        Assert.Equal("Reception", assignment.Role);
        Assert.Null(assignment.PractitionerId);

        var adminUsername = $"resp-{Guid.NewGuid():N}"[..18];
        using var createdAdmin = await Send(
            leader,
            HttpMethod.Post,
            "/api/team/members",
            new CreateTeamMember(
                "Carlos Responsável",
                adminUsername,
                fixture.Password,
                EstablishmentId: world.Clinic,
                Role: "Admin"
            )
        );
        Assert.Equal(HttpStatusCode.Created, createdAdmin.StatusCode);
        var adminMember = await createdAdmin.Content.ReadFromJsonAsync<TeamMemberView>();
        var adminAssignment = Assert.Single(adminMember!.Assignments);
        Assert.Equal("Admin", adminAssignment.Role);
        Assert.Null(adminAssignment.PractitionerId);

        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(
            await db.PractitionerStaffLinks.AnyAsync(x =>
                x.StaffMemberId == receptionMember.Id || x.StaffMemberId == adminMember.Id
            )
        );
        var practitioners = await leader.GetFromJsonAsync<JsonElement>("/api/practitioners");
        Assert.DoesNotContain(
            practitioners.EnumerateArray(),
            x => x.GetProperty("name").GetString() is "Rita Receção" or "Carlos Responsável"
        );
    }

    [PostgresFact]
    public async Task Reschedule_can_change_practitioner_enforcing_rules_audit_and_notice_outcome()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var first = await Employee(world, leader);
        var second = await Employee(world, leader);
        using var firstClient = await Login(world, first.Username);
        var resources = await Resources(world.Clinic);
        var initialStart = DateTimeOffset.UtcNow.AddDays(2);

        using var created = await Send(
            leader,
            HttpMethod.Post,
            "/api/appointments",
            new
            {
                patientId = resources.Patient,
                serviceId = resources.Service,
                practitionerId = first.Practitioner,
                startsAt = initialStart.ToString("O"),
                durationMinutes = 45,
            },
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // Own-agenda practitioner cannot move appointment to a colleague.
        using var forbiddenMove = await Send(
            firstClient,
            HttpMethod.Post,
            $"/api/appointments/{id}/reschedule",
            new RescheduleAppointment(initialStart.AddHours(1).ToString("O"), 45, second.Practitioner),
            version: 1
        );
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenMove.StatusCode);

        // Stale version returns 412.
        using var staleMove = await Send(
            leader,
            HttpMethod.Post,
            $"/api/appointments/{id}/reschedule",
            new RescheduleAppointment(initialStart.AddHours(1).ToString("O"), 45, second.Practitioner),
            version: 99
        );
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleMove.StatusCode);

        // Admin moves appointment to second practitioner and receives notice outcome.
        using var moved = await Send(
            leader,
            HttpMethod.Post,
            $"/api/appointments/{id}/reschedule",
            new RescheduleAppointment(initialStart.AddHours(2).ToString("O"), 45, second.Practitioner),
            version: 1
        );
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        var movedBody = await moved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(second.Practitioner, movedBody.GetProperty("practitionerId").GetGuid());
        Assert.Equal("none", movedBody.GetProperty("notice").GetProperty("status").GetString());

        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.True(
            await db.AuditEntries.AnyAsync(x =>
                x.ClinicId == world.Clinic
                && x.ResourceId == id
                && x.Action == "Appointment.PractitionerChanged"
            )
        );

        // Cancel returns notice outcome.
        using var cancelled = await Send(
            leader,
            HttpMethod.Post,
            $"/api/appointments/{id}/cancel",
            version: 2
        );
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        var cancelBody = await cancelled.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("none", cancelBody.GetProperty("notice").GetProperty("status").GetString());
    }
}
