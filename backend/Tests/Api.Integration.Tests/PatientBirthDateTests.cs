using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Dtos;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

// The birth date is validated against the clinic's local day, not the UTC day: near midnight the
// two disagree, so the server clock is fixed and the workspace zone is set explicitly per scenario.
public sealed class PatientBirthDateTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Create_and_update_accept_a_birth_date_on_the_clinic_day()
    {
        // Lisboa no verão (UTC+1): 2026-07-14T23:30Z já é 2026-07-15 localmente.
        var client = ClockClient(new DateTimeOffset(2026, 7, 14, 23, 30, 0, TimeSpan.Zero));
        await Login(client, "admin");
        await SetTimeZone(client, "Europe/Lisbon");

        var created = await Send(
            client,
            HttpMethod.Post,
            "/api/patients",
            new { name = "Paciente Verão", birthDate = "2026-07-15" }
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var patient = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = patient.GetProperty("id").GetGuid();
        Assert.Equal("2026-07-15", patient.GetProperty("birthDate").GetString());

        var updated = await Send(
            client,
            HttpMethod.Put,
            $"/api/patients/{id}",
            new
            {
                name = "Paciente Verão",
                version = 1,
                birthDate = "2026-07-15",
            }
        );
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
    }

    [PostgresFact]
    public async Task Create_and_update_reject_a_birth_date_ahead_of_the_clinic_day()
    {
        // Açores no inverno (UTC-1): 2026-12-29T00:30Z ainda é 2026-12-28 localmente, por isso
        // 2026-12-29 ainda é futuro no gabinete ainda que já seja o dia civil em UTC.
        var client = ClockClient(new DateTimeOffset(2026, 12, 29, 0, 30, 0, TimeSpan.Zero));
        await Login(client, "admin");
        await SetTimeZone(client, "Atlantic/Azores");

        var created = await Send(
            client,
            HttpMethod.Post,
            "/api/patients",
            new { name = "Paciente Inverno", birthDate = "2026-12-29" }
        );
        Assert.Equal(HttpStatusCode.BadRequest, created.StatusCode);

        var withoutBirthDate = await Send(
            client,
            HttpMethod.Post,
            "/api/patients",
            new { name = "Paciente Inverno" }
        );
        Assert.Equal(HttpStatusCode.Created, withoutBirthDate.StatusCode);
        var patient = await withoutBirthDate.Content.ReadFromJsonAsync<JsonElement>();
        var id = patient.GetProperty("id").GetGuid();

        var updated = await Send(
            client,
            HttpMethod.Put,
            $"/api/patients/{id}",
            new
            {
                name = "Paciente Inverno",
                version = 1,
                birthDate = "2026-12-29",
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, updated.StatusCode);

        // 2026-12-28 já é hoje nos Açores: aceite na criação e na atualização.
        var accepted = await Send(
            client,
            HttpMethod.Post,
            "/api/patients",
            new { name = "Paciente Véspera", birthDate = "2026-12-28" }
        );
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
    }

    private HttpClient ClockClient(DateTimeOffset now) =>
        fixture
            .Factory.WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services =>
                    services.AddSingleton<TimeProvider>(new FixedClock(now))
                )
            )
            .CreateClient(new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false });

    private async Task SetTimeZone(HttpClient client, string timeZone)
    {
        var current = (await client.GetFromJsonAsync<WorkspaceView>("/api/workspace"))!;
        var response = await Send(
            client,
            HttpMethod.Put,
            "/api/workspace",
            new UpdateWorkspace(current.Name, timeZone, current.Name, current.TimeZone)
        );
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<HttpClient> Login(HttpClient client, string username)
    {
        var response = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username, password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return client;
    }

    private static async Task<HttpResponseMessage> Send(
        HttpClient client,
        HttpMethod method,
        string url,
        object? body
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        var request = new HttpRequestMessage(method, url)
        {
            Content = body is null ? null : JsonContent.Create(body),
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        return await client.SendAsync(request);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
