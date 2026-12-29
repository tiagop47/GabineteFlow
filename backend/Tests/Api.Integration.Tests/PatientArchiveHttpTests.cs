using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using GabineteFlow.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class PatientArchiveHttpTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Archive_is_scoped_reversible_and_preserves_existing_bookings_and_history()
    {
        using var client = await LoginAsync();
        var marker = Guid.NewGuid().ToString("N")[..8];
        var name = $"Paciente de teste {marker}";
        var patient = await CreatePatientAsync(client, name);
        var (service, practitioner) = await CreateBookingResourcesAsync(client, marker);
        var appointment = new ScheduleAppointment(patient.Id, service, practitioner, "2031-03-03T10:00:00Z");
        var originalKey = Guid.NewGuid().ToString();
        using var booking = await BookAsync(client, appointment, originalKey);
        Assert.Equal(HttpStatusCode.Created, booking.StatusCode);
        var booked = await booking.Content.ReadFromJsonAsync<JsonElement>();
        var appointmentId = booked.GetProperty("id").GetGuid();

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var otherClinic = new Clinic(Guid.NewGuid(), "Gabinete de outra empresa", "Europe/Lisbon");
        var foreign = new Patient(otherClinic.Id, name, DateTimeOffset.UtcNow);
        foreign.Archive(DateTimeOffset.UtcNow);
        var legacy = new Patient(patient.OrganizationId, name, DateTimeOffset.UtcNow);
        legacy.Deactivate();
        var anonymized = new Patient(patient.OrganizationId, name, DateTimeOffset.UtcNow);
        anonymized.Anonymize("Paciente anonimizado " + marker);
        db.AddRange(
            otherClinic,
            new ClinicOrganization(otherClinic.Id, foreign.OrganizationId),
            foreign,
            legacy,
            anonymized
        );
        await db.SaveChangesAsync();

        using var archive = await SetActiveAsync(client, patient.Id, false, patient.Version);
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        var archived = Assert.IsType<PatientView>(await archive.Content.ReadFromJsonAsync<PatientView>());
        Assert.True(archived.IsArchived);
        Assert.False(archived.Active);
        Assert.Equal(patient.Version + 1, archived.Version);
        using var stale = await SetActiveAsync(client, patient.Id, false, patient.Version);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var repeat = await SetActiveAsync(client, patient.Id, false, archived.Version);
        Assert.Equal(archived, await repeat.Content.ReadFromJsonAsync<PatientView>());
        using var foreignRestore = await SetActiveAsync(client, foreign.Id, true, foreign.Version);
        Assert.Equal(HttpStatusCode.NotFound, foreignRestore.StatusCode);
        using var legacyRestore = await SetActiveAsync(client, legacy.Id, true, legacy.Version);
        using var anonymizedRestore = await SetActiveAsync(client, anonymized.Id, true, anonymized.Version);
        Assert.Equal(HttpStatusCode.Conflict, legacyRestore.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, anonymizedRestore.StatusCode);

        var list = await client.GetFromJsonAsync<PagedResult<PatientView>>(
            $"/api/patients/page?query={marker}"
        );
        var archivedList = await client.GetFromJsonAsync<PagedResult<PatientView>>(
            $"/api/patients/page?query={marker}&archived=true"
        );
        Assert.Contains(list!.Items, x => x.Id == legacy.Id && !x.IsArchived);
        Assert.DoesNotContain(list.Items, x => x.Id == patient.Id);
        Assert.Equal(archived, Assert.Single(archivedList!.Items));
        var options = await client.GetFromJsonAsync<PatientOptionView[]>(
            $"/api/appointments/patient-options?query={marker}"
        );
        Assert.Empty(options!);
        Assert.Equal(archived, await client.GetFromJsonAsync<PatientView>($"/api/patients/{patient.Id}"));

        var history = await client.GetFromJsonAsync<JsonElement>($"/api/patients/{patient.Id}/appointments");
        var historicalBooking = Assert
            .Single(history.GetProperty("items").EnumerateArray())
            .GetProperty("appointment");
        Assert.Equal(appointmentId, historicalBooking.GetProperty("id").GetGuid());
        Assert.Equal("Scheduled", historicalBooking.GetProperty("status").GetString());
        using var replay = await BookAsync(client, appointment, originalKey);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(
            appointmentId,
            (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid()
        );
        using var reschedule = await SendAsync(
            client,
            HttpMethod.Post,
            $"/api/appointments/{appointmentId}/reschedule",
            new RescheduleAppointment("2031-03-03T11:00:00Z", 30),
            version: booked.GetProperty("version").GetInt32()
        );
        Assert.Equal(HttpStatusCode.OK, reschedule.StatusCode);

        var newBooking = appointment with { StartsAt = "2031-03-03T12:00:00Z" };
        var newKey = Guid.NewGuid().ToString();
        using var blocked = await BookAsync(client, newBooking, newKey);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);

        using var restore = await SetActiveAsync(client, patient.Id, true, archived.Version);
        Assert.Equal(HttpStatusCode.OK, restore.StatusCode);
        var restored = Assert.IsType<PatientView>(await restore.Content.ReadFromJsonAsync<PatientView>());
        Assert.Equal(archived.Version + 1, restored.Version);
        Assert.True(restored.Active);
        Assert.False(restored.IsArchived);
        using var allowed = await BookAsync(client, newBooking, newKey);
        Assert.Equal(HttpStatusCode.Created, allowed.StatusCode);

        var audits = await db
            .AuditEntries.Where(x =>
                x.ResourceId == patient.Id
                && (x.Action == "Patient.Archived" || x.Action == "Patient.Reactivated")
            )
            .Select(x => x.Action)
            .OrderBy(x => x)
            .ToArrayAsync();
        Assert.Equal(["Patient.Archived", "Patient.Reactivated"], audits);
    }

    [PostgresFact]
    public async Task Archive_and_booking_wait_on_the_same_patient_lock_and_booking_reads_the_committed_archive()
    {
        using var client = await LoginAsync();
        var marker = Guid.NewGuid().ToString("N")[..8];
        var patient = await CreatePatientAsync(client, $"Paciente de teste {marker}");
        var (service, practitioner) = await CreateBookingResourcesAsync(client, marker);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.AdvisoryLockAsync($"schedule-patient:{patient.Id}", default);

        var archive = SetActiveAsync(client, patient.Id, false, patient.Version);
        await WaitForPatientLockWaitersAsync(db, 1);
        var booking = BookAsync(
            client,
            new ScheduleAppointment(patient.Id, service, practitioner, "2031-03-04T10:00:00Z"),
            Guid.NewGuid().ToString()
        );
        await WaitForPatientLockWaitersAsync(db, 2);
        // The archive was first in the PostgreSQL advisory lock queue.
        await transaction.CommitAsync();

        using var archived = await archive;
        using var blocked = await booking;
        Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.False(await db.Appointments.AnyAsync(x => x.PatientId == patient.Id));
    }

    private static async Task WaitForPatientLockWaitersAsync(ApplicationDbContext db, int count)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (
            await db
                .Database.SqlQueryRaw<int>(
                    """
                    SELECT count(*)::int AS "Value"
                    FROM pg_locks held
                    JOIN pg_locks waiter USING (locktype, database, classid, objid, objsubid)
                    WHERE held.pid = pg_backend_pid() AND held.locktype = 'advisory'
                      AND held.granted AND NOT waiter.granted
                    """
                )
                .SingleAsync(timeout.Token) < count
        )
        {
            await Task.Delay(20, timeout.Token);
        }
    }

    private async Task<HttpClient> LoginAsync()
    {
        var client = fixture.Client();
        using var response = await SendAsync(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = "admin", password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return client;
    }

    private static async Task<PatientView> CreatePatientAsync(HttpClient client, string name)
    {
        using var response = await SendAsync(
            client,
            HttpMethod.Post,
            "/api/patients",
            new CreatePatient(name)
        );
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return Assert.IsType<PatientView>(await response.Content.ReadFromJsonAsync<PatientView>());
    }

    private async Task<(Guid Service, Guid Practitioner)> CreateBookingResourcesAsync(
        HttpClient client,
        string marker
    )
    {
        using var response = await SendAsync(
            client,
            HttpMethod.Post,
            "/api/services",
            new CreateService($"Consulta {marker}", 30, 25)
        );
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var service = Assert.IsType<ServiceView>(await response.Content.ReadFromJsonAsync<ServiceView>());
        var practitioner = await FixtureStaffProvisioning.PractitionerAsync(
            fixture,
            $"Profissional {marker}"
        );
        return (service.Id, practitioner);
    }

    private static Task<HttpResponseMessage> SetActiveAsync(
        HttpClient client,
        Guid id,
        bool active,
        int version
    )
    {
        return SendAsync(
            client,
            HttpMethod.Put,
            $"/api/patients/{id}/active",
            new ChangeActive(active, version)
        );
    }

    private static Task<HttpResponseMessage> BookAsync(
        HttpClient client,
        ScheduleAppointment request,
        string key
    )
    {
        return SendAsync(client, HttpMethod.Post, "/api/appointments", request, key);
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object body,
        string? key = null,
        int? version = null
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        if (version.HasValue)
        {
            request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        }

        return await client.SendAsync(request);
    }
}
