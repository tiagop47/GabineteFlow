using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Commercial;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed partial class TeamAndOwnAgendaTests
{
    [PostgresFact]
    public async Task Billed_team_agenda_shows_colleagues_billed_in_xd_only_with_an_active_xd_licence()
    {
        var xd = new TestXd();
        await using var world = await CreateWorld(xd);
        await using var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        var subscriptionId = await admin
            .Subscriptions.Where(x => x.OrganizationId == world.Organization)
            .Select(x => x.Id)
            .SingleAsync();
        var licence = new SubscriptionModule(
            Guid.NewGuid(),
            subscriptionId,
            ModuleCatalog.XdSync,
            ModuleScope.Organization,
            null,
            DateTimeOffset.UtcNow
        );
        admin.SubscriptionModules.Add(licence);
        await admin.SaveChangesAsync();

        using var leader = await Login(world);
        var viewer = await Employee(world, leader);
        var colleague = await Employee(world, leader);
        var own = await Resources(world.Clinic);
        var billed = await Resources(world.Clinic);
        var unbilled = await Resources(world.Clinic);
        var unlinked = await Resources(world.Clinic);

        async Task<Guid> Book((Guid Patient, Guid Service) resources, Guid practitioner, string startsAt)
        {
            using var response = await Send(
                leader,
                HttpMethod.Post,
                "/api/appointments",
                new ScheduleAppointment(resources.Patient, resources.Service, practitioner, startsAt),
                Guid.NewGuid().ToString()
            );
            Assert.True(
                response.StatusCode == HttpStatusCode.Created,
                await response.Content.ReadAsStringAsync()
            );
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }

        var ownId = await Book(own, viewer.Practitioner, "2030-01-07T09:00:00Z");
        var billedId = await Book(billed, colleague.Practitioner, "2030-01-07T10:00:00Z");
        var unbilledId = await Book(unbilled, colleague.Practitioner, "2030-01-07T11:00:00Z");
        var unlinkedId = await Book(unlinked, colleague.Practitioner, "2030-01-07T12:00:00Z");
        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.CustomerReferences.AddRange(
                new ExternalCustomerReference(
                    world.Clinic,
                    billed.Patient,
                    xd.ConnectionId,
                    11,
                    "C-11",
                    DateTimeOffset.UtcNow
                ),
                new ExternalCustomerReference(
                    world.Clinic,
                    unbilled.Patient,
                    xd.ConnectionId,
                    12,
                    "C-12",
                    DateTimeOffset.UtcNow
                )
            );
            await db.SaveChangesAsync();
        }

        // Invoiced the same local day (Lisbon is UTC in January); the unbilled patient only on another day.
        xd.Billed.Add(new XdBilledDay("c-11", new DateOnly(2030, 1, 7)));
        xd.Billed.Add(new XdBilledDay("C-12", new DateOnly(2030, 1, 8)));

        await SetPermissions(leader, viewer.Member.Id, StaffPermissions.TeamAgendaBilled);
        using var employee = await Login(world, viewer.Username);
        Assert.Contains("Agenda.ReadBoardBilledOnly", await Capabilities(employee));
        const string range = "?from=2030-01-07T00:00:00Z&to=2030-01-08T00:00:00Z";

        async Task<Guid[]> Board()
        {
            return (await employee.GetFromJsonAsync<JsonElement>("/api/agenda/team" + range))
                .GetProperty("appointments")
                .EnumerateArray()
                .Select(x => x.GetProperty("id").GetGuid())
                .ToArray();
        }

        var visible = await Board();
        Assert.Contains(ownId, visible);
        Assert.Contains(billedId, visible);
        Assert.DoesNotContain(unbilledId, visible);
        Assert.DoesNotContain(unlinkedId, visible);
        Assert.Equal(2, visible.Length);

        // XD down: fail closed, only the employee's own appointments remain.
        xd.Unavailable = true;
        Assert.Equal([ownId], await Board());
        xd.Unavailable = false;

        licence.Deactivate();
        await admin.SaveChangesAsync();
        Assert.Equal([ownId], await Board());

        // Both grants: the full team agenda wins.
        await SetPermissions(
            leader,
            viewer.Member.Id,
            StaffPermissions.TeamAgenda,
            StaffPermissions.TeamAgendaBilled
        );
        Assert.Equal(4, (await Board()).Length);
        Assert.DoesNotContain("Agenda.ReadBoardBilledOnly", await Capabilities(employee));
    }
}
