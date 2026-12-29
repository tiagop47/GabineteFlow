using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using GabineteFlow.Scheduling.Availability;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class AppointmentSeriesTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Series = "/api/appointments/series";
    private const string ClosedDay = "2030-01-14T10:00:00Z";

    private static string At(string time) => $"2030-01-07T{time}:00Z";

    [PostgresFact]
    public async Task Preview_reports_hours_practitioner_machine_cleanup_patient_and_both_sides_of_overlaps()
    {
        var seed = await SeedAsync();
        using var client = await LoginAsync();
        var request = seed.Request;
        var other = await FixtureStaffProvisioning.PractitionerAsync(fixture, "Outro profissional");
        await BookAsync(client, seed.OtherPatient, seed.PlainService, request.PractitionerId, "09:00");
        await BookAsync(client, seed.OtherPatient, request.ServiceId, other, "11:00");
        await BookAsync(client, request.PatientId, seed.PlainService, other, "13:00");

        var preview = await PreviewAsync(
            client,
            request with
            {
                StartsAt =
                [
                    At("10:00"),
                    At("08:00"),
                    ClosedDay,
                    At("09:00"),
                    At("11:30"),
                    At("13:00"),
                    At("15:30"),
                    At("15:00"),
                ],
            }
        );
        Assert.False(preview.CanCommit);
        Assert.Equal(30, preview.DurationMinutes);
        Assert.Equal(40m, preview.ExpectedPrice);
        Assert.Equal(Enumerable.Range(0, 8), preview.Slots.Select(x => x.Index));
        Assert.Equal(
            new[]
            {
                "Available",
                "Warning",
                "Warning",
                "Conflict",
                "Conflict",
                "Conflict",
                "Conflict",
                "Conflict",
            },
            preview.Slots.Select(x => x.Status)
        );
        Assert.Null(preview.Slots[0].Reason);
        Assert.All(preview.Slots.Skip(1), slot => Assert.False(string.IsNullOrWhiteSpace(slot.Reason)));
        Assert.All(preview.Slots, slot => Assert.Equal(slot.StartsAt.AddMinutes(30), slot.EndsAt));
        var adjacent = await PreviewAsync(client, request with { StartsAt = [At("11:40"), At("12:20")] });
        Assert.True(adjacent.CanCommit);
        Assert.All(adjacent.Slots, slot => Assert.Equal("Available", slot.Status));

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(
            await db.Appointments.AnyAsync(a =>
                a.ClinicId == fixture.ClinicId
                && a.PatientId == request.PatientId
                && a.ServiceId == request.ServiceId
            )
        );
    }

    [PostgresFact]
    public async Task Commit_preserves_input_order_audits_warnings_and_replays_only_the_same_normalized_series()
    {
        var seed = await SeedAsync();
        using var client = await LoginAsync();
        var request = seed.Request with
        {
            StartsAt = [ClosedDay, At("14:00"), At("10:00")],
            DurationMinutes = 45,
            ExpectedPrice = 19.50m,
            AdministrativeNotes = "  Série  ",
        };
        var preview = await PreviewAsync(client, request);
        Assert.True(preview.CanCommit);
        Assert.Equal("Warning", preview.Slots[0].Status);
        Assert.Equal(45, preview.DurationMinutes);
        var key = new string('s', 90);
        using var created = await CommitAsync(client, request, key);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("false", Assert.Single(created.Headers.GetValues("Idempotency-Replayed")));
        var result = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(result.GetProperty("replayed").GetBoolean());
        var slots = result.GetProperty("appointments").EnumerateArray().ToArray();
        var ids = slots.Select(x => x.GetProperty("id").GetGuid()).ToArray();
        Assert.Equal(3, ids.Distinct().Count());
        Assert.Equal(
            preview.Slots.Select(x => x.StartsAt),
            slots.Select(x => x.GetProperty("startsAt").GetDateTimeOffset())
        );
        Assert.All(
            slots,
            slot =>
            {
                Assert.Equal(19.50m, slot.GetProperty("expectedPrice").GetDecimal());
                Assert.Equal("Série", slot.GetProperty("administrativeNotes").GetString());
                Assert.Equal(
                    slot.GetProperty("startsAt").GetDateTimeOffset().AddMinutes(45),
                    slot.GetProperty("endsAt").GetDateTimeOffset()
                );
            }
        );

        var equivalent = request with
        {
            StartsAt = [ClosedDay, At("14:00"), "2030-01-07T11:00:00+01:00"],
            ExpectedPrice = 19.5m,
            AdministrativeNotes = "Série",
        };
        using var replay = await CommitAsync(client, equivalent, key);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("Idempotency-Replayed")));
        var replayed = await replay.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(replayed.GetProperty("replayed").GetBoolean());
        Assert.Equal(
            ids,
            replayed.GetProperty("appointments").EnumerateArray().Select(x => x.GetProperty("id").GetGuid())
        );
        using var changed = await CommitAsync(client, request with { ExpectedPrice = 20m }, key);
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(
            3,
            await db.Appointments.CountAsync(a =>
                a.ClinicId == fixture.ClinicId && a.PatientId == request.PatientId
            )
        );
        var records = await db
            .IdempotencyRecords.Where(x => x.ClinicId == fixture.ClinicId && ids.Contains(x.AppointmentId))
            .ToDictionaryAsync(x => x.Key);
        Assert.Equal(ids, Enumerable.Range(0, ids.Length).Select(i => records[$"{key}#{i}"].AppointmentId));
        Assert.Single(records.Values.Select(x => x.RequestHash).Distinct());
        var audits = await db
            .AuditEntries.Where(x => x.ClinicId == fixture.ClinicId && ids.Contains(x.ResourceId))
            .ToListAsync();
        Assert.All(
            ids,
            id => Assert.Single(audits, x => x.ResourceId == id && x.Action == "Appointment.Created")
        );
        Assert.Equal(
            ids[0],
            Assert.Single(audits, x => x.Action == "Appointment.OutsideUsualHours").ResourceId
        );
    }

    [PostgresFact]
    public async Task Second_slot_machine_conflict_rolls_back_first_slot_and_leaves_the_key_reusable()
    {
        var seed = await SeedAsync();
        using var client = await LoginAsync();
        var other = await FixtureStaffProvisioning.PractitionerAsync(fixture, "Outra agenda");
        await BookAsync(client, seed.OtherPatient, seed.Request.ServiceId, other, "11:00");
        var key = Guid.NewGuid().ToString();
        var request = seed.Request with { StartsAt = [At("09:00"), At("11:30")] };
        using var rejected = await CommitAsync(client, request, key);
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(
            await db.Appointments.AnyAsync(a =>
                a.ClinicId == fixture.ClinicId && a.PatientId == request.PatientId
            )
        );
        Assert.False(
            await db.IdempotencyRecords.AnyAsync(x => x.ClinicId == fixture.ClinicId && x.Key.StartsWith(key))
        );
        using var overlap = await CommitAsync(
            client,
            request with
            {
                StartsAt = [At("09:00"), At("09:30")],
            },
            key
        );
        Assert.Equal(HttpStatusCode.Conflict, overlap.StatusCode);
        using var retry = await CommitAsync(
            client,
            request with
            {
                StartsAt = [At("09:00"), At("11:40")],
            },
            key
        );
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
    }

    [PostgresFact]
    public async Task Both_endpoints_hide_services_from_another_clinic()
    {
        var seed = await SeedAsync();
        using var client = await LoginAsync();
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var foreign = new Clinic(Guid.NewGuid(), "Outro gabinete");
        var service = new Service(foreign.Id, "Consulta externa", 30, 25);
        db.AddRange(foreign, service);
        await db.SaveChangesAsync();
        var request = seed.Request with { ServiceId = service.Id };
        using var preview = await PostPreviewAsync(client, request);
        using var commit = await CommitAsync(client, request, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.NotFound, preview.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, commit.StatusCode);
    }

    [PostgresFact]
    public async Task Employees_can_book_only_their_own_series_and_receive_personal_views()
    {
        var seed = await SeedAsync();
        using var client = await LoginAsync(seed.Username);
        var request = seed.Request with { AdministrativeNotes = "Reservado" };
        Assert.True((await PreviewAsync(client, request)).CanCommit);
        using var created = await CommitAsync(client, request, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var result = await created.Content.ReadFromJsonAsync<JsonElement>();
        var slot = Assert.Single(result.GetProperty("appointments").EnumerateArray());
        Assert.Equal(request.PractitionerId, slot.GetProperty("practitionerId").GetGuid());
        Assert.False(slot.TryGetProperty("expectedPrice", out _));
        Assert.False(slot.TryGetProperty("administrativeNotes", out _));

        var other = request with { PractitionerId = Guid.NewGuid() };
        using var preview = await PostPreviewAsync(client, other);
        using var commit = await CommitAsync(client, other, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Forbidden, preview.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, commit.StatusCode);
    }

    private sealed record Setup(
        ScheduleAppointmentSeriesRequest Request,
        Guid PlainService,
        Guid OtherPatient,
        string Username
    );

    private async Task<Setup> SeedAsync()
    {
        var clinic = fixture.ClinicId;
        var account = await FixtureStaffProvisioning.PractitionerAccountAsync(fixture, "Agenda de série");
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == clinic)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var patient = new Patient(organization, "Cliente da série", DateTimeOffset.UtcNow);
        var other = new Patient(organization, "Outro cliente", DateTimeOffset.UtcNow);
        var equipment = new Equipment(clinic, $"Laser {Guid.NewGuid():N}", cleanupMinutes: 10);
        var service = new Service(clinic, "Laser", 30, 40, equipmentId: equipment.Id);
        var plain = new Service(clinic, "Consulta", 30, 35);
        var availability = new PractitionerAvailability(
            clinic,
            account.PractitionerId,
            "Europe/Lisbon",
            new AvailabilityDefinition(true, [new WeeklyWindow(1, 540, 1020)], [new DateOnly(2030, 1, 14)], 0)
        );
        db.AddRange(patient, other, equipment, service, plain, availability);
        await db.SaveChangesAsync();
        return new Setup(
            new ScheduleAppointmentSeriesRequest(
                patient.Id,
                service.Id,
                account.PractitionerId,
                [At("10:00")]
            ),
            plain.Id,
            other.Id,
            account.Username
        );
    }

    private async Task<HttpClient> LoginAsync(string username = "admin")
    {
        var client = fixture.Client();
        using var login = await OnlineBookingTests.Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username, password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        return client;
    }

    private static async Task BookAsync(
        HttpClient client,
        Guid patient,
        Guid service,
        Guid practitioner,
        string time
    )
    {
        using var response = await OnlineBookingTests.Send(
            client,
            HttpMethod.Post,
            "/api/appointments",
            new ScheduleAppointment(patient, service, practitioner, At(time)),
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static Task<HttpResponseMessage> PostPreviewAsync(
        HttpClient client,
        ScheduleAppointmentSeriesRequest request
    ) =>
        OnlineBookingTests.Send(
            client,
            HttpMethod.Post,
            $"{Series}/preview",
            new PreviewAppointmentSeriesRequest(
                request.PatientId,
                request.ServiceId,
                request.PractitionerId,
                request.StartsAt,
                request.DurationMinutes
            )
        );

    private static async Task<AppointmentSeriesPreviewResponse> PreviewAsync(
        HttpClient client,
        ScheduleAppointmentSeriesRequest request
    )
    {
        using var response = await PostPreviewAsync(client, request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AppointmentSeriesPreviewResponse>())!;
    }

    private static Task<HttpResponseMessage> CommitAsync(
        HttpClient client,
        ScheduleAppointmentSeriesRequest request,
        string key
    ) => OnlineBookingTests.Send(client, HttpMethod.Post, Series, request, key);
}
