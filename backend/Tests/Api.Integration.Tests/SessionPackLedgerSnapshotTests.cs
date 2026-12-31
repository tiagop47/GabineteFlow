using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class SessionPackLedgerSnapshotTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Consume_stores_snapshot_columns_not_reason_and_anonymization_preserves_replay()
    {
        using var client = await Login();
        var (patient, service, practitioner) = await Seed(client);
        var article = await Article(client);
        await Template(client, article, 1);
        using var sold = await Sell(client, article, patient);
        Assert.Equal(HttpStatusCode.Created, sold.StatusCode);

        var packs = await client.GetFromJsonAsync<JsonElement[]>($"/api/session-packs/patients/{patient}");
        var pack = Assert.Single(packs!);
        var packId = pack.GetProperty("id").GetGuid();
        var packVersion = pack.GetProperty("version").GetInt32();

        // Add and then subtract 1 via Adjust so the ledger holds free-text reasons while ending at balance 1.
        using var plus = await Send(
            client,
            HttpMethod.Post,
            $"/api/session-packs/{packId}/adjust",
            new
            {
                delta = 1,
                reason = "Ajuste temporário para Maria",
                version = packVersion,
            }
        );
        Assert.Equal(HttpStatusCode.OK, plus.StatusCode);
        using var minus = await Send(
            client,
            HttpMethod.Post,
            $"/api/session-packs/{packId}/adjust",
            new
            {
                delta = -1,
                reason = "Reposição do ajuste",
                version = packVersion + 1,
            }
        );
        Assert.Equal(HttpStatusCode.OK, minus.StatusCode);

        // A past appointment: anonymization refuses patients with future appointments.
        using var booked = await Send(
            client,
            HttpMethod.Post,
            "/api/appointments",
            new
            {
                patientId = patient,
                serviceId = service,
                practitionerId = practitioner,
                startsAt = DateTimeOffset.UtcNow.AddHours(-3),
            },
            Key()
        );
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        var appointment = (await booked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var key = Key();
        using var settled = await Send(
            client,
            HttpMethod.Post,
            $"/api/appointments/{appointment}/settle-pack",
            new { packId },
            key
        );
        Assert.Equal(HttpStatusCode.OK, settled.StatusCode);

        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var consume = await db
                .SessionPackLedgerEntries.AsNoTracking()
                .SingleAsync(x => x.ClinicId == fixture.ClinicId && x.IdempotencyKey == key);
            Assert.Null(consume.Reason);
            Assert.True(consume.SettlementExplicitPack);
            Assert.Equal(2, consume.GrantedAfter);
            Assert.Equal(1, consume.ConsumedAfter);
        }

        // Balance is now 0, so the patient can be anonymized.
        var view = await client.GetFromJsonAsync<JsonElement>($"/api/patients/{patient}");
        using var anonymized = await Send(
            client,
            HttpMethod.Post,
            $"/api/patients/{patient}/anonymize",
            new
            {
                confirmName = view.GetProperty("name").GetString(),
                version = view.GetProperty("version").GetInt32(),
            }
        );
        Assert.Equal(HttpStatusCode.NoContent, anonymized.StatusCode);

        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var entries = await db
                .SessionPackLedgerEntries.AsNoTracking()
                .Where(x => x.ClinicId == fixture.ClinicId && x.PackId == packId)
                .ToListAsync();
            Assert.All(entries, entry => Assert.Null(entry.Reason));
            var consume = Assert.Single(entries, x => x.Kind == SessionPackLedgerKind.Consume);
            Assert.True(consume.SettlementExplicitPack);
            Assert.Equal(2, consume.GrantedAfter);
            Assert.Equal(1, consume.ConsumedAfter);
        }

        // Idempotent replay still works with the preserved snapshot columns and rejects mode changes.
        using var replayed = await Send(
            client,
            HttpMethod.Post,
            $"/api/appointments/{appointment}/settle-pack",
            new { packId },
            key
        );
        Assert.Equal(HttpStatusCode.OK, replayed.StatusCode);
        var body = await replayed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, body.GetProperty("remainingSessions").GetInt32());
        Assert.Equal(2, body.GetProperty("grantedSessions").GetInt32());
        Assert.Equal(1, body.GetProperty("consumedSessions").GetInt32());

        using var implicitMismatch = await Send(
            client,
            HttpMethod.Post,
            $"/api/appointments/{appointment}/settle-pack",
            new { packId = (Guid?)null },
            key
        );
        Assert.Equal(HttpStatusCode.Conflict, implicitMismatch.StatusCode);
    }

    [PostgresFact]
    public async Task Replay_falls_back_to_pack_totals_for_legacy_consume_without_snapshot()
    {
        using var client = await Login();
        var (patient, service, practitioner) = await Seed(client);
        var article = await Article(client);
        await Template(client, article, 3);
        using var sold = await Sell(client, article, patient);
        Assert.Equal(HttpStatusCode.Created, sold.StatusCode);

        var first = await Appointment(client, patient, service, practitioner);
        var second = await Appointment(client, patient, service, practitioner);
        var firstKey = Key();
        using var settledFirst = await Send(
            client,
            HttpMethod.Post,
            $"/api/appointments/{first}/settle-pack",
            new { packId = (Guid?)null },
            firstKey
        );
        Assert.Equal(HttpStatusCode.OK, settledFirst.StatusCode);

        // Simulate a legacy Consume entry written before snapshot columns existed.
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db
                .SessionPackLedgerEntries.Where(x =>
                    x.ClinicId == fixture.ClinicId && x.IdempotencyKey == firstKey
                )
                .ExecuteUpdateAsync(x =>
                    x.SetProperty(e => e.SettlementExplicitPack, (bool?)null)
                        .SetProperty(e => e.GrantedAfter, (int?)null)
                        .SetProperty(e => e.ConsumedAfter, (int?)null)
                );
        }

        using var settledSecond = await Send(
            client,
            HttpMethod.Post,
            $"/api/appointments/{second}/settle-pack",
            new { packId = (Guid?)null },
            Key()
        );
        Assert.Equal(HttpStatusCode.OK, settledSecond.StatusCode);

        // Without snapshot columns, replay falls back to the pack's current totals (1 remaining, 2 consumed).
        using var replay = await Send(
            client,
            HttpMethod.Post,
            $"/api/appointments/{first}/settle-pack",
            new { packId = (Guid?)null },
            firstKey
        );
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var body = await replay.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, body.GetProperty("remainingSessions").GetInt32());
        Assert.Equal(3, body.GetProperty("grantedSessions").GetInt32());
        Assert.Equal(2, body.GetProperty("consumedSessions").GetInt32());
    }

    private async Task<HttpClient> Login()
    {
        var client = fixture.Client();
        using var login = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = "admin", password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        return client;
    }

    private static string Key()
    {
        return Guid.NewGuid().ToString("N");
    }

    private async Task<(Guid Patient, Guid Service, Guid Practitioner)> Seed(HttpClient client)
    {
        var patient = (
            await Created(
                client,
                "/api/patients",
                new { name = "Paciente " + Guid.NewGuid().ToString("N")[..8] }
            )
        )
            .GetProperty("id")
            .GetGuid();
        var service = (
            await Created(
                client,
                "/api/services",
                new
                {
                    name = "Serviço " + Guid.NewGuid().ToString("N")[..8],
                    durationMinutes = 30,
                    price = 35m,
                }
            )
        ).GetProperty("id").GetGuid();
        var practitioner = await CreatePractitioner("Profissional " + Guid.NewGuid().ToString("N")[..6]);
        return (patient, service, practitioner);
    }

    private async Task<Guid> CreatePractitioner(string name)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = new AppUser
        {
            UserName = "fixture-" + Guid.NewGuid().ToString("N"),
            ClinicId = fixture.ClinicId,
        };
        Assert.True((await users.CreateAsync(user, fixture.Password)).Succeeded);
        Assert.True((await users.AddToRoleAsync(user, "Practitioner")).Succeeded);
        var staff = new StaffMember(organization, user.Id, name);
        var practitioner = new Practitioner(fixture.ClinicId, name);
        db.StaffMembers.Add(staff);
        db.Practitioners.Add(practitioner);
        db.PractitionerStaffLinks.Add(
            new PractitionerStaffLink(fixture.ClinicId, practitioner.Id, organization, staff.Id)
        );
        await db.SaveChangesAsync();
        return practitioner.Id;
    }

    private static async Task<Guid> Article(HttpClient client)
    {
        return (
            await Created(
                client,
                "/api/articles",
                new
                {
                    name = "Pack " + Guid.NewGuid().ToString("N")[..8],
                    price = 50m,
                    taxRate = 23m,
                    kind = "Product",
                }
            )
        ).GetProperty("id").GetGuid();
    }

    private static async Task Template(HttpClient client, Guid article, int sessionCount)
    {
        using var created = await Send(
            client,
            HttpMethod.Post,
            "/api/session-packs/templates",
            new { articleId = article, sessionCount }
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }

    private static Task<HttpResponseMessage> Sell(HttpClient client, Guid article, Guid patientId)
    {
        return Send(
            client,
            HttpMethod.Post,
            "/api/sales",
            new
            {
                method = "Cash",
                patientId,
                items = new[] { new { articleId = article, quantity = 1 } },
            },
            Key()
        );
    }

    private static int nextAppointmentOffset;

    private static async Task<Guid> Appointment(
        HttpClient client,
        Guid patient,
        Guid service,
        Guid practitioner
    )
    {
        var offset = Interlocked.Increment(ref nextAppointmentOffset);
        using var created = await Send(
            client,
            HttpMethod.Post,
            "/api/appointments",
            new
            {
                patientId = patient,
                serviceId = service,
                practitionerId = practitioner,
                startsAt = DateTimeOffset.UtcNow.AddDays(4).AddHours(offset * 2).ToString("O"),
            },
            Key()
        );
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> Created(HttpClient client, string url, object body)
    {
        using var response = await Send(client, HttpMethod.Post, url, body);
        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            await response.Content.ReadAsStringAsync()
        );
        return await response.Content.ReadFromJsonAsync<JsonElement>();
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
}
