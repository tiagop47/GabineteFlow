using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Xunit.Abstractions;

namespace GabineteFlow.Api.Integration.Tests;

// Scheduling must not slow down as history grows: with years of past appointments, the queries behind
// slot search, booking, the agenda and the shared team agenda have to stay on index ranges. Asserted with
// PostgreSQL's own counter of full table scans, on the SQL the application really generates.
[Collection(SerialMeasurementCollection.Name)]
public sealed class AppointmentScaleTests(PostgresFixture fixture, ITestOutputHelper output)
    : IClassFixture<PostgresFixture>
{
    private const int History = 60_000;

    [PostgresFact]
    public async Task Daily_scheduling_queries_never_scan_the_whole_appointment_history()
    {
        var client = fixture.Client();
        Assert.Equal(
            HttpStatusCode.NoContent,
            (
                await Send(
                    client,
                    HttpMethod.Post,
                    "/api/auth/login",
                    new { username = "admin", password = fixture.Password }
                )
            ).StatusCode
        );
        var service = await Created(
            await Send(
                client,
                HttpMethod.Post,
                "/api/services",
                new
                {
                    name = "Escala",
                    durationMinutes = 30,
                    price = 10,
                }
            )
        );
        var practitioner = await FixtureStaffProvisioning.PractitionerAsync(fixture, "Profissional escala");
        var patient = await Created(
            await Send(client, HttpMethod.Post, "/api/patients", new { name = "Paciente escala" })
        );
        var other = await Created(
            await Send(client, HttpMethod.Post, "/api/patients", new { name = "Outro paciente" })
        );

        await using (var connection = new NpgsqlConnection(fixture.Connection))
        {
            await connection.OpenAsync();
            // Years of consecutive completed appointments for one practitioner, all before the tested day.
            await Execute(
                connection,
                $"""
                INSERT INTO "Appointments" ("Id","ClinicId","OrganizationId","PatientId","ServiceId","PractitionerId",
                  "StartsAt","EndsAt","ExpectedPrice","ServiceName","Status","Version")
                SELECT gen_random_uuid(), '{fixture.ClinicId}', o."OrganizationId", '{patient}', '{service}', '{practitioner}',
                  t, t + interval '30 minutes', 10, 'Escala', 'Completed', 1
                FROM "ClinicOrganizations" o,
                  generate_series(timestamptz '2027-01-01' - {History} * interval '30 minutes', timestamptz '2027-01-01' - interval '30 minutes', interval '30 minutes') t
                WHERE o."ClinicId" = '{fixture.ClinicId}';
                ANALYZE "Appointments";
                """
            );
        }

        var before = await SequentialScans();
        var clock = Stopwatch.StartNew();

        const string day = "2027-01-04";
        using (
            var slots = await client.GetAsync(
                $"/api/availability/slots?practitionerId={practitioner}&serviceId={service}&from={day}T00:00:00Z&to={day}T23:59:00Z"
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, slots.StatusCode);
        }

        using (
            var booking = await Send(
                client,
                HttpMethod.Post,
                "/api/appointments",
                new
                {
                    patientId = other,
                    serviceId = service,
                    practitionerId = practitioner,
                    startsAt = $"{day}T10:00:00Z",
                },
                Guid.NewGuid().ToString()
            )
        )
        {
            Assert.Equal(HttpStatusCode.Created, booking.StatusCode);
        }

        using (
            var agenda = await client.GetAsync(
                $"/api/appointments?from={day}T00:00:00Z&to=2027-01-05T00:00:00Z"
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, agenda.StatusCode);
        }

        using (
            var team = await client.GetAsync($"/api/agenda/team?from={day}T00:00:00Z&to=2027-01-11T00:00:00Z")
        )
        {
            Assert.Equal(HttpStatusCode.OK, team.StatusCode);
        }

        output.WriteLine($"4 pedidos sobre {History} marcações históricas: {clock.ElapsedMilliseconds} ms");
        Assert.Equal(before, await SequentialScans());
    }

    // Cumulative statistics are flushed when a backend exits: close the pooled API connections first.
    private async Task<long> SequentialScans()
    {
        NpgsqlConnection.ClearAllPools();
        await Task.Delay(500);
        await using var connection = new NpgsqlConnection(fixture.Connection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """SELECT pg_stat_force_next_flush(); SELECT coalesce(seq_scan, 0) FROM pg_stat_user_tables WHERE relname = 'Appointments'""",
            connection
        );
        await using var reader = await command.ExecuteReaderAsync();
        await reader.NextResultAsync();
        await reader.ReadAsync();
        return reader.GetInt64(0);
    }

    private static async Task Execute(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 120 };
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<HttpResponseMessage> Send(
        HttpClient client,
        HttpMethod method,
        string url,
        object body,
        string? key = null
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        return await client.SendAsync(request);
    }

    private static async Task<Guid> Created(HttpResponseMessage response)
    {
        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            await response.Content.ReadAsStringAsync()
        );
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }
}
