using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed partial class ApiTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Appointment_receipt_is_atomic_unique_and_persists_across_sessions_with_contact()
    {
        var seed = await Seed();
        using var client = seed.Client;
        using var updated = await Send(
            client,
            $"/api/patients/{seed.Patient}",
            new
            {
                name = "Paciente com contacto",
                phone = "912345678",
                email = "patient@example.invalid",
                version = 1,
            },
            method: HttpMethod.Put
        );
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var appointment = await Created(
            await Send(
                client,
                "/api/appointments",
                Booking(seed.Patient, seed.Service, seed.Practitioner),
                Guid.NewGuid().ToString()
            )
        );
        using var secondClient = await Login();
        var body = new
        {
            appointmentId = appointment,
            patientId = seed.Patient,
            type = "Income",
            method = "Cash",
            amount = 35,
            description = "Recebimento da consulta",
        };
        var results = await Task.WhenAll(
            Enumerable
                .Range(0, 5)
                .Select(index =>
                    Send(index % 2 == 0 ? client : secondClient, "/api/cash-register/movements", body)
                )
        );
        Assert.Single(results, response => response.StatusCode == HttpStatusCode.Created);
        var outcomes = string.Join(
            " | ",
            await Task.WhenAll(
                results.Select(async response =>
                    $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}"
                )
            )
        );
        Assert.True(results.Count(response => response.StatusCode == HttpStatusCode.Conflict) == 4, outcomes);
        foreach (var response in results)
        {
            response.Dispose();
        }

        var details = await secondClient.GetFromJsonAsync<JsonElement>(
            $"/api/appointments/{appointment}?enrichXd=false"
        );
        Assert.Equal("912345678", details.GetProperty("contact").GetProperty("phone").GetString());
        Assert.Equal(
            "patient@example.invalid",
            details.GetProperty("contact").GetProperty("email").GetString()
        );
        Assert.Equal(35, details.GetProperty("payment").GetProperty("amount").GetDecimal());
        using var repeated = await Send(secondClient, "/api/cash-register/movements", body);
        Assert.Equal(HttpStatusCode.Conflict, repeated.StatusCode);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.True((await db.Appointments.SingleAsync(x => x.Id == appointment)).PaymentRecorded);
        var movement = Assert.Single(
            await db.CashMovements.Where(x => x.AppointmentId == appointment).ToListAsync()
        );
        Assert.Single(
            await db
                .AuditEntries.Where(x => x.ResourceId == movement.Id && x.Action == "CashMovement.Created")
                .ToListAsync()
        );
        using var foreign = await Send(
            client,
            "/api/cash-register/movements",
            new
            {
                appointmentId = Guid.NewGuid(),
                type = "Income",
                method = "Cash",
                amount = 35,
                description = "Invalid appointment",
            }
        );
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
    }

    [PostgresFact]
    public async Task Failed_receipt_rolls_back_the_payment_marker_and_can_be_retried()
    {
        var seed = await Seed();
        using var client = seed.Client;
        var appointment = await Created(
            await Send(
                client,
                "/api/appointments",
                Booking(seed.Patient, seed.Service, seed.Practitioner),
                Guid.NewGuid().ToString()
            )
        );
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        const string constraint = "test_payment_rollback";
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE \"CashMovements\" ADD CONSTRAINT \"test_payment_rollback\" CHECK (\"Description\" <> 'test_payment_rollback')"
        );
        try
        {
            using var failed = await Send(
                client,
                "/api/cash-register/movements",
                new
                {
                    appointmentId = appointment,
                    patientId = seed.Patient,
                    type = "Income",
                    method = "Cash",
                    amount = 35,
                    description = constraint,
                }
            );
            Assert.True((int)failed.StatusCode >= 400);
            Assert.False(
                (await db.Appointments.AsNoTracking().SingleAsync(x => x.Id == appointment)).PaymentRecorded
            );
            Assert.Empty(await db.CashMovements.Where(x => x.AppointmentId == appointment).ToListAsync());
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE \"CashMovements\" DROP CONSTRAINT \"test_payment_rollback\""
            );
        }

        using var retry = await Send(
            client,
            "/api/cash-register/movements",
            new
            {
                appointmentId = appointment,
                patientId = seed.Patient,
                type = "Income",
                method = "Cash",
                amount = 35,
                description = "Retry after rolled back save",
            }
        );
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
    }

    [PostgresFact]
    public async Task Payment_backfill_preserves_legacy_duplicate_movements_and_blocks_further_receipts()
    {
        var seed = await Seed();
        using var client = seed.Client;
        var appointment = await Created(
            await Send(
                client,
                "/api/appointments",
                Booking(seed.Patient, seed.Service, seed.Practitioner),
                Guid.NewGuid().ToString()
            )
        );
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        // Legacy input deliberately bypasses today's API guard; the migration must retain the entire ledger.
        db.CashMovements.AddRange(
            Enumerable
                .Range(0, 2)
                .Select(index =>
                    CashMovement.Create(
                        fixture.ClinicId,
                        Domain.Enums.CashMovementType.Income,
                        Domain.Enums.PaymentMethod.Cash,
                        35,
                        "Legacy receipt",
                        "legacy-operator",
                        DateTimeOffset.UtcNow.AddMinutes(index),
                        appointment,
                        seed.Patient
                    )
                )
        );
        await db.SaveChangesAsync();
        var migration = new Infrastructure.Migrations.AppointmentPaymentRecorded();
        var backfill = migration
            .UpOperations.OfType<Microsoft.EntityFrameworkCore.Migrations.Operations.SqlOperation>()
            .Single()
            .Sql;
        await db.Database.ExecuteSqlRawAsync(backfill);
        Assert.True(
            (await db.Appointments.AsNoTracking().SingleAsync(x => x.Id == appointment)).PaymentRecorded
        );
        Assert.Equal(2, await db.CashMovements.CountAsync(x => x.AppointmentId == appointment));
        using var blocked = await Send(
            client,
            "/api/cash-register/movements",
            new
            {
                appointmentId = appointment,
                patientId = seed.Patient,
                type = "Income",
                method = "Cash",
                amount = 35,
                description = "Must not duplicate legacy payment",
            }
        );
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal(2, await db.CashMovements.CountAsync(x => x.AppointmentId == appointment));
    }

    [PostgresFact]
    public async Task Session_exposes_clinic_timezone_and_unknown_api_is_not_spa_html()
    {
        using var client = await Login();
        var session = await client.GetFromJsonAsync<JsonElement>("/api/auth/me");
        Assert.Equal("Europe/Lisbon", session.GetProperty("timeZone").GetString());
        Assert.False(string.IsNullOrWhiteSpace(session.GetProperty("clinicName").GetString()));
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync("/api/nonexistent-endpoint")).StatusCode
        );
    }

    [PostgresFact]
    public async Task Local_month_crossing_dst_can_be_queried()
    {
        using var client = await Login();
        var response = await client.GetAsync(
            "/api/appointments?from=2026-09-30T23:00:00Z&to=2026-11-01T00:00:00Z"
        );
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (
                await client.GetAsync("/api/appointments?from=2026-09-01T00:00:00Z&to=2026-11-01T00:00:00Z")
            ).StatusCode
        );
    }

    private static async Task<string> Csrf(HttpClient client)
    {
        return (await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf"))
            .GetProperty("token")
            .GetString()!;
    }

    private static async Task<HttpResponseMessage> Send(
        HttpClient client,
        string url,
        object? body = null,
        string? key = null,
        string? version = null,
        HttpMethod? method = null
    )
    {
        var request = new HttpRequestMessage(method ?? HttpMethod.Post, url)
        {
            Content = body is null ? null : JsonContent.Create(body),
        };
        request.Headers.Add("X-CSRF-TOKEN", await Csrf(client));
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
        var response = await Send(client, "/api/auth/login", new { username, password = fixture.Password });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return client;
    }

    private static async Task<Guid> Created(HttpResponseMessage response)
    {
        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            await response.Content.ReadAsStringAsync()
        );
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<(HttpClient Client, Guid Patient, Guid Service, Guid Practitioner)> Seed()
    {
        var client = await Login();
        var patient = await Created(await Send(client, "/api/patients", new { name = "Paciente teste" }));
        var service = await Created(
            await Send(
                client,
                "/api/services",
                new
                {
                    name = "Serviço livre",
                    durationMinutes = 45,
                    price = 35,
                }
            )
        );
        var practitioner = await FixtureStaffProvisioning.PractitionerAsync(fixture, "Profissional teste");
        return (client, patient, service, practitioner);
    }

    private static object Booking(Guid patient, Guid service, Guid practitioner, string? start = null)
    {
        return new
        {
            patientId = patient,
            serviceId = service,
            practitionerId = practitioner,
            startsAt = start ?? "2026-10-02T15:00:00+01:00",
        };
    }

    [PostgresFact]
    public async Task Anonymous_and_csrf_are_enforced()
    {
        using var client = fixture.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/patients")).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (
                await client.PostAsJsonAsync(
                    "/api/auth/login",
                    new { username = "admin", password = fixture.Password }
                )
            ).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (
                await Send(client, "/api/auth/login", new { username = "admin", password = "incorrect" })
            ).StatusCode
        );
    }

    [PostgresFact]
    public async Task Reception_can_schedule_but_cannot_configure_services()
    {
        using var client = await Login("reception");
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (
                await Send(
                    client,
                    "/api/services",
                    new
                    {
                        name = "Serviço",
                        durationMinutes = 30,
                        price = 10,
                    }
                )
            ).StatusCode
        );
        await Created(await Send(client, "/api/patients", new { name = "Paciente receção" }));
    }

    [PostgresFact]
    public async Task Patient_appointment_survive_new_host_and_default_price_is_snapshot()
    {
        var s = await Seed();
        using var client = s.Client;
        var id = await Created(
            await Send(
                client,
                "/api/appointments",
                Booking(s.Patient, s.Service, s.Practitioner),
                Guid.NewGuid().ToString()
            )
        );
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var service = await db.Services.SingleAsync(x => x.Id == s.Service);
            service.ChangePrice(99);
            await db.SaveChangesAsync();
            Assert.True(
                await db.AuditEntries.AnyAsync(x => x.ResourceId == id && x.Action == "Appointment.Created")
            );
        }

        await using var restarted = new TestFactory(fixture.Connection, fixture.ClinicId, fixture.Xd);
        using var freshClient = restarted.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        Assert.Equal(
            HttpStatusCode.NoContent,
            (
                await Send(
                    freshClient,
                    "/api/auth/login",
                    new { username = "admin", password = fixture.Password }
                )
            ).StatusCode
        );
        var response = await freshClient.GetAsync($"/api/appointments/{id}?enrichXd=true");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(35, data.GetProperty("appointment").GetProperty("expectedPrice").GetDecimal());
        Assert.Equal("NotLinked", data.GetProperty("xd").GetProperty("status").GetString());
    }

    [PostgresFact]
    public async Task Repeated_request_creates_once_and_changed_payload_conflicts()
    {
        var s = await Seed();
        using var client = s.Client;
        var key = Guid.NewGuid().ToString();
        var request = Booking(s.Patient, s.Service, s.Practitioner);
        var id = await Created(await Send(client, "/api/appointments", request, key));
        var replay = await Send(client, "/api/appointments", request, key);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(id, (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        Assert.Equal(
            HttpStatusCode.Conflict,
            (
                await Send(
                    client,
                    "/api/appointments",
                    Booking(s.Patient, s.Service, s.Practitioner, "2026-10-03T15:00:00+01:00"),
                    key
                )
            ).StatusCode
        );
    }

    [PostgresFact]
    public async Task Concurrent_overlap_has_one_winner_and_adjacent_slot_is_allowed()
    {
        var s = await Seed();
        using var client = s.Client;
        var results = await Task.WhenAll(
            Send(
                client,
                "/api/appointments",
                Booking(s.Patient, s.Service, s.Practitioner),
                Guid.NewGuid().ToString()
            ),
            Send(
                client,
                "/api/appointments",
                Booking(s.Patient, s.Service, s.Practitioner),
                Guid.NewGuid().ToString()
            )
        );
        Assert.Single(results, x => x.StatusCode == HttpStatusCode.Created);
        Assert.Single(results, x => x.StatusCode == HttpStatusCode.Conflict);
        await Created(
            await Send(
                client,
                "/api/appointments",
                Booking(s.Patient, s.Service, s.Practitioner, "2026-10-02T15:45:00+01:00"),
                Guid.NewGuid().ToString()
            )
        );
    }

    [PostgresFact]
    public async Task Concurrent_reschedules_to_one_slot_have_one_winner_and_keep_losing_booking()
    {
        var s = await Seed();
        using var client = s.Client;
        using var otherClient = await Login();
        var first = await Created(
            await Send(
                client,
                "/api/appointments",
                Booking(s.Patient, s.Service, s.Practitioner, "2026-10-05T09:00:00+01:00"),
                Guid.NewGuid().ToString()
            )
        );
        var second = await Created(
            await Send(
                client,
                "/api/appointments",
                Booking(s.Patient, s.Service, s.Practitioner, "2026-10-05T10:00:00+01:00"),
                Guid.NewGuid().ToString()
            )
        );
        var target = new { startsAt = "2026-10-05T14:00:00+01:00", durationMinutes = 45 };

        var results = await Task.WhenAll(
            Send(client, $"/api/appointments/{first}/reschedule", target, version: "\"1\""),
            Send(otherClient, $"/api/appointments/{second}/reschedule", target, version: "\"1\"")
        );

        Assert.Single(results, x => x.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, x => x.StatusCode == HttpStatusCode.Conflict);
        var winner = results[0].IsSuccessStatusCode ? first : second;
        var loser = winner == first ? second : first;
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var winningBooking = await db.Appointments.AsNoTracking().SingleAsync(x => x.Id == winner);
        var losingBooking = await db.Appointments.AsNoTracking().SingleAsync(x => x.Id == loser);
        Assert.Equal(DateTimeOffset.Parse(target.startsAt), winningBooking.StartsAt);
        Assert.Equal(2, winningBooking.Version);
        Assert.Equal(1, losingBooking.Version);
        Assert.Equal(
            DateTimeOffset.Parse(loser == first ? "2026-10-05T09:00:00+01:00" : "2026-10-05T10:00:00+01:00"),
            losingBooking.StartsAt
        );
        Assert.Equal(
            1,
            await db.AuditEntries.CountAsync(x =>
                x.ResourceId == winner && x.Action == "Appointment.Rescheduled"
            )
        );
        Assert.False(
            await db.AuditEntries.AnyAsync(x =>
                x.ResourceId == loser && x.Action == "Appointment.Rescheduled"
            )
        );
        foreach (var response in results)
        {
            response.Dispose();
        }
    }

    [PostgresFact]
    public async Task Concurrent_updates_of_one_booking_reject_the_stale_version()
    {
        var s = await Seed();
        using var client = s.Client;
        using var otherClient = await Login();
        var id = await Created(
            await Send(
                client,
                "/api/appointments",
                Booking(s.Patient, s.Service, s.Practitioner),
                Guid.NewGuid().ToString()
            )
        );
        var results = await Task.WhenAll(
            Send(client, $"/api/appointments/{id}/confirm", version: "\"1\""),
            Send(otherClient, $"/api/appointments/{id}/cancel", version: "\"1\"")
        );
        Assert.Single(results, x => x.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, x => x.StatusCode == HttpStatusCode.PreconditionFailed);
        foreach (var response in results)
        {
            response.Dispose();
        }
    }

    [PostgresFact]
    public async Task Concurrent_same_idempotency_key_has_one_appointment()
    {
        var s = await Seed();
        using var client = s.Client;
        using var otherClient = await Login();
        var key = Guid.NewGuid().ToString();
        var results = await Task.WhenAll(
            Enumerable
                .Range(0, 12)
                .Select(index =>
                    Send(
                        index % 2 == 0 ? client : otherClient,
                        "/api/appointments",
                        Booking(s.Patient, s.Service, s.Practitioner),
                        key
                    )
                )
        );
        Assert.Single(results, x => x.StatusCode == HttpStatusCode.Created);
        Assert.Equal(11, results.Count(x => x.StatusCode == HttpStatusCode.OK));
        var ids = new List<Guid>();
        foreach (var response in results)
        {
            ids.Add((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
            response.Dispose();
        }

        var appointmentId = Assert.Single(ids.Distinct());
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(
            1,
            await db.AuditEntries.CountAsync(x =>
                x.ResourceId == appointmentId && x.Action == "Appointment.Created"
            )
        );
    }

    [PostgresFact]
    public async Task Same_patient_cannot_book_two_practitioners_at_once()
    {
        var s = await Seed();
        using var client = s.Client;
        var other = await FixtureStaffProvisioning.PractitionerAsync(fixture, "Outro profissional");
        await Created(
            await Send(
                client,
                "/api/appointments",
                Booking(s.Patient, s.Service, s.Practitioner),
                Guid.NewGuid().ToString()
            )
        );
        Assert.Equal(
            HttpStatusCode.Conflict,
            (
                await Send(
                    client,
                    "/api/appointments",
                    Booking(s.Patient, s.Service, other),
                    Guid.NewGuid().ToString()
                )
            ).StatusCode
        );
    }

    [PostgresFact]
    public async Task Concurrent_same_patient_different_practitioners_has_one_winner()
    {
        var s = await Seed();
        using var client = s.Client;
        using var otherClient = await Login();
        var other = await FixtureStaffProvisioning.PractitionerAsync(
            fixture,
            "Other concurrent professional"
        );
        var results = await Task.WhenAll(
            Enumerable
                .Range(0, 12)
                .Select(index =>
                    Send(
                        index % 2 == 0 ? client : otherClient,
                        "/api/appointments",
                        Booking(s.Patient, s.Service, index % 2 == 0 ? s.Practitioner : other),
                        Guid.NewGuid().ToString()
                    )
                )
        );
        Assert.Single(results, response => response.StatusCode == HttpStatusCode.Created);
        Assert.Equal(11, results.Count(response => response.StatusCode == HttpStatusCode.Conflict));
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Single(await db.Appointments.Where(x => x.PatientId == s.Patient).ToListAsync());
        foreach (var result in results)
        {
            result.Dispose();
        }
    }

    [PostgresFact]
    public async Task Cancel_frees_slot_and_stale_update_is_rejected()
    {
        var s = await Seed();
        using var client = s.Client;
        var id = await Created(
            await Send(
                client,
                "/api/appointments",
                Booking(s.Patient, s.Service, s.Practitioner),
                Guid.NewGuid().ToString()
            )
        );
        Assert.Equal(
            HttpStatusCode.OK,
            (await Send(client, $"/api/appointments/{id}/cancel", version: "\"1\"")).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.PreconditionFailed,
            (await Send(client, $"/api/appointments/{id}/confirm", version: "\"1\"")).StatusCode
        );
        await Created(
            await Send(
                client,
                "/api/appointments",
                Booking(s.Patient, s.Service, s.Practitioner),
                Guid.NewGuid().ToString()
            )
        );
    }

    [PostgresFact]
    public async Task Another_clinics_patient_cannot_be_read_or_scheduled()
    {
        var s = await Seed();
        using var client = s.Client;
        var otherClinic = Guid.NewGuid();
        var patient = new Patient(otherClinic, "Outro gabinete", DateTimeOffset.UtcNow);
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Clinics.Add(new Clinic(otherClinic, "Outro"));
            db.Patients.Add(patient);
            await db.SaveChangesAsync();
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/patients/{patient.Id}")).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (
                await Send(
                    client,
                    "/api/appointments",
                    Booking(patient.Id, s.Service, s.Practitioner),
                    Guid.NewGuid().ToString()
                )
            ).StatusCode
        );
    }

    [PostgresFact]
    public async Task Duplicate_xd_import_is_atomic_and_inactive_customer_is_rejected()
    {
        using var client = await Login();
        var id = Random.Shared.Next(1000, 999999);
        await Created(await Send(client, "/api/patients/import-from-xd", new { customerId = id }));
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await Send(client, "/api/patients/import-from-xd", new { customerId = id })).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await Send(client, "/api/patients/import-from-xd", new { customerId = 410 })).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await Send(client, "/api/patients/import-from-xd", new { customerId = 404 })).StatusCode
        );
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(1, await db.CustomerReferences.CountAsync(x => x.CustomerId == id));
    }

    [PostgresFact]
    public async Task Xd_failure_does_not_break_local_appointment()
    {
        var s = await Seed();
        using var client = s.Client;
        Assert.Equal(
            HttpStatusCode.NoContent,
            (
                await Send(
                    client,
                    $"/api/patients/{s.Patient}/xd-reference",
                    new { customerId = Random.Shared.Next(1000, 999999) },
                    method: HttpMethod.Put
                )
            ).StatusCode
        );
        var id = await Created(
            await Send(
                client,
                "/api/appointments",
                Booking(s.Patient, s.Service, s.Practitioner),
                Guid.NewGuid().ToString()
            )
        );
        fixture.Xd.Unavailable = true;
        try
        {
            var response = await client.GetAsync($"/api/appointments/{id}?enrichXd=true");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(
                "Unavailable",
                (await response.Content.ReadFromJsonAsync<JsonElement>())
                    .GetProperty("xd")
                    .GetProperty("status")
                    .GetString()
            );
            Assert.Equal(
                HttpStatusCode.ServiceUnavailable,
                (await Send(client, "/api/patients/import-from-xd", new { customerId = 12345 })).StatusCode
            );
        }
        finally
        {
            fixture.Xd.Unavailable = false;
        }
    }

    [PostgresFact]
    public async Task Reschedule_conflict_rolls_back_and_list_uses_overlap_interval()
    {
        var s = await Seed();
        using var client = s.Client;
        var first = await Created(
            await Send(
                client,
                "/api/appointments",
                Booking(s.Patient, s.Service, s.Practitioner),
                Guid.NewGuid().ToString()
            )
        );
        var second = await Created(
            await Send(
                client,
                "/api/appointments",
                Booking(s.Patient, s.Service, s.Practitioner, "2026-10-02T16:00:00+01:00"),
                Guid.NewGuid().ToString()
            )
        );
        Assert.Equal(
            HttpStatusCode.Conflict,
            (
                await Send(
                    client,
                    $"/api/appointments/{second}/reschedule",
                    new { startsAt = "2026-10-02T15:10:00+01:00", durationMinutes = 30 },
                    version: "\"1\""
                )
            ).StatusCode
        );
        var current = await client.GetFromJsonAsync<JsonElement>($"/api/appointments/{second}");
        Assert.Equal(1, current.GetProperty("appointment").GetProperty("version").GetInt32());
        var list = await client.GetFromJsonAsync<JsonElement>(
            $"/api/appointments?from=2026-10-02T14:20:00Z&to=2026-10-02T14:30:00Z&patientId={s.Patient}"
        );
        Assert.Equal(first, Assert.Single(list.EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(
            HttpStatusCode.OK,
            (
                await Send(
                    client,
                    $"/api/appointments/{second}/reschedule",
                    new { startsAt = "2026-10-03T15:00:00+01:00", durationMinutes = 30 },
                    version: "\"1\""
                )
            ).StatusCode
        );
    }

    [PostgresFact]
    public async Task Concurrent_import_does_not_leave_orphan_patient()
    {
        using var client = await Login();
        var externalId = Random.Shared.Next(1000000, 9999999);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var before = await db.Patients.CountAsync();
        var results = await Task.WhenAll(
            Send(client, "/api/patients/import-from-xd", new { customerId = externalId }),
            Send(client, "/api/patients/import-from-xd", new { customerId = externalId })
        );
        Assert.Single(results, x => x.StatusCode == HttpStatusCode.Created);
        Assert.Single(results, x => x.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(before + 1, await db.Patients.CountAsync());
    }

    [PostgresFact]
    public async Task Logout_and_authenticated_csrf_are_enforced()
    {
        using var client = await Login();
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await client.PostAsJsonAsync("/api/patients", new { name = "Sem token" })).StatusCode
        );
        Assert.Equal(HttpStatusCode.NoContent, (await Send(client, "/api/auth/logout")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/patients")).StatusCode);
    }
}
