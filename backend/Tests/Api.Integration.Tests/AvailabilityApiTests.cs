using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using GabineteFlow.Scheduling.Availability;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class AvailabilityApiTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static async Task<HttpResponseMessage> Send(
        HttpClient client,
        HttpMethod method,
        string path,
        object body,
        string? key = null,
        string? version = null
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        if (version is not null)
        {
            request.Headers.Add("If-Match", version);
        }

        return await client.SendAsync(request);
    }

    private async Task<HttpClient> Login(string username = "admin")
    {
        var client = fixture.Client();
        using var login = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username, password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        return client;
    }

    private async Task<(Guid Practitioner, Guid Patient, Guid Service)> Seed()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var practitioner = await FixtureStaffProvisioning.PractitionerAsync(
            fixture,
            "Availability professional"
        );
        var patient = new Patient(fixture.ClinicId, "Availability patient", DateTimeOffset.UtcNow);
        var service = new Service(fixture.ClinicId, "Consultation", 45, 30);
        db.AddRange(patient, service);
        await db.SaveChangesAsync();
        return (practitioner, patient.Id, service.Id);
    }

    private static object Booking((Guid Practitioner, Guid Patient, Guid Service) seed, string time)
    {
        return new
        {
            patientId = seed.Patient,
            serviceId = seed.Service,
            practitionerId = seed.Practitioner,
            startsAt = time,
        };
    }

    [PostgresFact]
    public async Task Manual_overtime_is_audited_while_conflicts_versions_roles_and_clinic_scope_remain_enforced()
    {
        var seed = await Seed();
        using var client = await Login();
        var path = $"/api/practitioners/{seed.Practitioner}/availability";
        var initial = (await client.GetFromJsonAsync<AvailabilityView>(path))!;
        Assert.Equal(0, initial.Version);
        Assert.False(initial.Enforced);
        var definition = new AvailabilityDefinition(
            true,
            [new WeeklyWindow(1, 540, 780)],
            [new DateOnly(2030, 1, 14)],
            0
        );
        using var saved = await Send(client, HttpMethod.Put, path, definition);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        using var stale = await Send(client, HttpMethod.Put, path, definition);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var outside = await Send(
            client,
            HttpMethod.Post,
            "/api/appointments",
            Booking(seed, "2030-01-07T08:00:00Z"),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, outside.StatusCode);
        var outsideId = (await outside.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var overlap = await Send(
            client,
            HttpMethod.Post,
            "/api/appointments",
            Booking(seed, "2030-01-07T08:15:00Z"),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Conflict, overlap.StatusCode);
        using var absent = await Send(
            client,
            HttpMethod.Post,
            "/api/appointments",
            Booking(seed, "2030-01-14T09:00:00Z"),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, absent.StatusCode);
        using var inside = await Send(
            client,
            HttpMethod.Post,
            "/api/appointments",
            Booking(seed, "2030-01-07T09:00:00Z"),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, inside.StatusCode);
        var appointment = (await inside.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var reschedule = await Send(
            client,
            HttpMethod.Post,
            $"/api/appointments/{appointment}/reschedule",
            new { startsAt = "2030-01-07T07:00:00Z", durationMinutes = 45 },
            version: "\"1\""
        );
        Assert.Equal(HttpStatusCode.OK, reschedule.StatusCode);
        using var close = await Send(
            client,
            HttpMethod.Put,
            path,
            new AvailabilityDefinition(true, [], [], 1)
        );
        Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        Assert.Equal(2, (await client.GetFromJsonAsync<AvailabilityView>(path))!.Version);
        using var slotsResponse = await client.GetAsync(
            $"/api/availability/slots?practitionerId={seed.Practitioner}&serviceId={seed.Service}&from=2030-01-07T00:00:00Z&to=2030-01-08T00:00:00Z"
        );
        Assert.True(slotsResponse.IsSuccessStatusCode, await slotsResponse.Content.ReadAsStringAsync());
        var slots = await slotsResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(slots.GetProperty("items").EnumerateArray());
        await using (var auditScope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = auditScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var audits = await db
                .AuditEntries.Where(entry => entry.Action == "Appointment.OutsideUsualHours")
                .ToListAsync();
            Assert.Single(audits, entry => entry.ResourceId == outsideId);
            Assert.Single(audits, entry => entry.ResourceId == appointment);
            Assert.All(audits, entry => Assert.False(string.IsNullOrWhiteSpace(entry.ActorId)));
            Assert.Equal(
                3,
                await db.Appointments.CountAsync(entry => entry.PractitionerId == seed.Practitioner)
            );
        }

        using var reception = await Login("reception");
        Assert.Equal(HttpStatusCode.Forbidden, (await reception.GetAsync(path)).StatusCode);
        using var denied = await Send(
            reception,
            HttpMethod.Put,
            path,
            new AvailabilityDefinition(false, [], [], 1)
        );
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        var foreignClinic = Guid.NewGuid();
        var foreign = new Practitioner(foreignClinic, "Foreign professional");
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Clinics.Add(new Clinic(foreignClinic, "Foreign clinic"));
            db.Practitioners.Add(foreign);
            await db.SaveChangesAsync();
        }

        using var foreignWrite = await Send(
            client,
            HttpMethod.Put,
            $"/api/practitioners/{foreign.Id}/availability",
            new AvailabilityDefinition(false, [], [], 0)
        );
        Assert.Equal(HttpStatusCode.NotFound, foreignWrite.StatusCode);
    }

    [PostgresFact]
    public async Task Concurrent_usual_schedule_change_and_manual_booking_preserve_both_intentions()
    {
        var seed = await Seed();
        using var bookingClient = await Login();
        using var scheduleClient = await Login();
        var path = $"/api/practitioners/{seed.Practitioner}/availability";
        var results = await Task.WhenAll(
            Send(
                bookingClient,
                HttpMethod.Post,
                "/api/appointments",
                Booking(seed, "2030-01-07T09:00:00Z"),
                Guid.NewGuid().ToString()
            ),
            Send(scheduleClient, HttpMethod.Put, path, new AvailabilityDefinition(true, [], [], 0))
        );
        Assert.All(results, response => Assert.True(response.IsSuccessStatusCode));
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var schedule = await db
            .PractitionerAvailability.AsNoTracking()
            .SingleOrDefaultAsync(x => x.PractitionerId == seed.Practitioner);
        var bookings = await db
            .Appointments.AsNoTracking()
            .Where(x => x.PractitionerId == seed.Practitioner)
            .ToListAsync();
        Assert.True(schedule?.Enforced);
        Assert.Single(bookings);
        foreach (var result in results)
        {
            result.Dispose();
        }
    }
}
