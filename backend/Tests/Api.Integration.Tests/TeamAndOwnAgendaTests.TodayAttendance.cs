using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace GabineteFlow.Api.Integration.Tests;

public sealed partial class TeamAndOwnAgendaTests
{
    [PostgresFact]
    public async Task Today_reports_arrival_and_in_service_to_the_leader_and_to_the_employees_own_agenda()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var first = await Employee(world, leader);
        var second = await Employee(world, leader);
        var resources = await Resources(world.Clinic);
        var (_, noon) = TodayAtNoon();
        var ownId = await CreateBooking(leader, Booking(resources, first.Practitioner, noon));
        var colleagueId = await CreateBooking(
            leader,
            Booking(resources, second.Practitioner, DateTimeOffset.Parse(noon).AddHours(2).ToString("O"))
        );

        using var ownArrived = await Send(
            leader,
            HttpMethod.Post,
            $"/api/appointments/{ownId}/arrival",
            version: 1
        );
        Assert.Equal(HttpStatusCode.OK, ownArrived.StatusCode);
        using var colleagueArrived = await Send(
            leader,
            HttpMethod.Post,
            $"/api/appointments/{colleagueId}/attendance",
            new { state = "Arrived" },
            version: 1
        );
        Assert.Equal(HttpStatusCode.OK, colleagueArrived.StatusCode);
        using var colleagueInService = await Send(
            leader,
            HttpMethod.Post,
            $"/api/appointments/{colleagueId}/attendance",
            new { state = "InService" },
            version: 2
        );
        Assert.Equal(HttpStatusCode.OK, colleagueInService.StatusCode);

        var admin = await leader.GetFromJsonAsync<JsonElement>("/api/today");
        Assert.Equal("Arrived", AttendanceOf(admin, ownId));
        Assert.Equal("InService", AttendanceOf(admin, colleagueId));

        using var employee = await Login(world, first.Username);
        var own = await employee.GetFromJsonAsync<JsonElement>("/api/today");
        Assert.Equal("Arrived", AttendanceOf(own, ownId));
    }

    private static async Task<Guid> CreateBooking(HttpClient client, object booking)
    {
        using var created = await Send(
            client,
            HttpMethod.Post,
            "/api/appointments",
            booking,
            Guid.NewGuid().ToString()
        );
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static string? AttendanceOf(JsonElement today, Guid appointmentId)
    {
        return today
            .GetProperty("agenda")
            .GetProperty("appointments")
            .EnumerateArray()
            .Single(x => x.GetProperty("id").GetGuid() == appointmentId)
            .GetProperty("attendance")
            .GetString();
    }
}
