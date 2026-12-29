using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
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

    [PostgresFact]
    public async Task Update_accepts_an_unchanged_birth_date_shared_across_clinic_time_zones()
    {
        // 2026-12-29T00:30Z já é 2026-12-29 em Lisboa mas ainda 2026-12-28 nos Açores: um doente
        // criado em Lisboa pode ser aberto nos Açores sem que a data inalterada falhe a validação.
        var fixedNow = new DateTimeOffset(2026, 12, 29, 0, 30, 0, TimeSpan.Zero);
        var world = await CreateSharedWorld();
        await using var host = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Setup:InitializeOnStart", "false");
            builder.UseSetting("ConnectionStrings:Clinic", fixture.Connection);
            builder.UseSetting("ConnectionStrings:Admin", fixture.Connection);
            builder.UseSetting("ConnectionStrings:Entitlements", fixture.Connection);
            builder.UseSetting(
                "DataProtection:Path",
                Path.Combine(Path.GetTempPath(), "gabineteflow-test-keys")
            );
            builder.ConfigureTestServices(services =>
                services.AddSingleton<TimeProvider>(new FixedClock(fixedNow))
            );
        });
        using var lisbon = await LoginClinic(host, world.Lisbon);
        using var azores = await LoginClinic(host, world.Azores);

        var created = await Send(
            lisbon,
            HttpMethod.Post,
            "/api/patients",
            new { name = "Paciente partilhado", birthDate = "2026-12-29" }
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var patient = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = patient.GetProperty("id").GetGuid();
        Assert.Equal("2026-12-29", patient.GetProperty("birthDate").GetString());

        // Mesma data explicitamente reenviada a partir dos Açores, com uma correção de telefone.
        var unchanged = await Send(
            azores,
            HttpMethod.Put,
            $"/api/patients/{id}",
            new
            {
                name = "Paciente partilhado",
                version = 1,
                phone = "+351912000000",
                birthDate = "2026-12-29",
            }
        );
        Assert.True(unchanged.StatusCode == HttpStatusCode.OK, await unchanged.Content.ReadAsStringAsync());

        // Uma data realmente diferente continua a ser validada contra o dia local dos Açores.
        var current = await azores.GetFromJsonAsync<JsonElement>($"/api/patients/{id}");
        var version = current.GetProperty("version").GetInt32();
        var future = await Send(
            azores,
            HttpMethod.Put,
            $"/api/patients/{id}",
            new
            {
                name = "Paciente partilhado",
                version,
                birthDate = "2026-12-30",
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, future.StatusCode);
    }

    private async Task<(Guid Lisbon, Guid Azores)> CreateSharedWorld()
    {
        var now = DateTimeOffset.UtcNow;
        var organization = new Organization(Guid.NewGuid(), "Shared organization", null, null, now);
        var lisbon = Guid.NewGuid();
        var azores = Guid.NewGuid();
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var adminId = await db.Users.Where(x => x.UserName == "admin").Select(x => x.Id).SingleAsync();
            db.Clinics.AddRange(
                new Clinic(lisbon, "Lisboa", "Europe/Lisbon"),
                new Clinic(azores, "Açores", "Atlantic/Azores")
            );
            db.ClinicOrganizations.AddRange(
                new ClinicOrganization(lisbon, organization.Id),
                new ClinicOrganization(azores, organization.Id)
            );
            await db.SaveChangesAsync();
            await using var admin = new AdminDbContext(
                new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
            );
            await admin.Database.MigrateAsync();
            var subscription = new Subscription(
                Guid.NewGuid(),
                organization.Id,
                SubscriptionStatus.Active,
                now.AddDays(-1),
                now.AddDays(30),
                10
            );
            admin.AddRange(
                organization,
                new Establishment(lisbon, organization.Id, "Lisboa", "Europe/Lisbon", now),
                new Establishment(azores, organization.Id, "Açores", "Atlantic/Azores", now),
                subscription,
                new SubscriptionModule(
                    Guid.NewGuid(),
                    subscription.Id,
                    "Core",
                    ModuleScope.Organization,
                    null,
                    now
                ),
                new OrganizationLeader(organization.Id, adminId)
            );
            await admin.SaveChangesAsync();
        }

        return (lisbon, azores);
    }

    private async Task<HttpClient> LoginClinic(WebApplicationFactory<Program> host, Guid clinic)
    {
        var client = host.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        client.DefaultRequestHeaders.Add("X-Establishment-Id", clinic.ToString());
        await Login(client, "admin");
        return client;
    }

    private HttpClient ClockClient(DateTimeOffset now)
    {
        return fixture
            .Factory.WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services =>
                    services.AddSingleton<TimeProvider>(new FixedClock(now))
                )
            )
            .CreateClient(
                new WebApplicationFactoryClientOptions
                {
                    BaseAddress = new Uri("https://localhost"),
                    AllowAutoRedirect = false,
                }
            );
    }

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
        public override DateTimeOffset GetUtcNow()
        {
            return now;
        }
    }
}
