using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit.Abstractions;

namespace GabineteFlow.Api.Integration.Tests;

// Adversarial concurrency: two clinics of one organization, a staff member shared by both (travel buffer),
// shared patients, and parallel create/reschedule/cancel squeezed into a 3-hour window. Afterwards the
// database must hold no overlap for any practitioner, patient or staff member, no buffer violation between
// clinics, no deadlock, and every refusal must be an explained conflict — never a disguised error.
public sealed class AppointmentStressTests(PostgresFixture fixture, ITestOutputHelper output)
    : IClassFixture<PostgresFixture>
{
    private const string Day = "2031-05-05";
    private const int Operations = 400;
    private const int Parallelism = 32;
    private const int TravelBuffer = 30;

    private static readonly string[] Explained =
    [
        "Este cliente já tem outra marcação neste horário na organização.",
        "Este funcionário já tem outra marcação neste horário.",
        "O colaborador tem outra marcação ou não dispõe do tempo de deslocação entre gabinetes.",
    ];

    private sealed record Clinic(HttpClient Client, Guid Id, Guid[] Practitioners, Guid[] Services);

    private sealed record Booked(Guid Id, int Version, Clinic Clinic);

    [PostgresFact]
    public async Task Parallel_bookings_reschedules_and_cancellations_never_break_an_invariant()
    {
        var (first, second) = await Seed();
        var patients = await Patients(first.Client, 10);
        var deadlocksBefore = await Deadlocks();
        var random = new Random(20311505);
        var plan = Enumerable
            .Range(0, Operations)
            .Select(_ => (Kind: random.Next(10), Seed: random.Next()))
            .ToArray();
        var booked = new ConcurrentBag<Booked>();
        var statuses = new ConcurrentDictionary<string, int>();
        var failures = new ConcurrentBag<string>();
        var latencies = new ConcurrentBag<double>();
        using var gate = new SemaphoreSlim(Parallelism);
        var clock = Stopwatch.StartNew();

        await Task.WhenAll(
            plan.Select(async step =>
            {
                await gate.WaitAsync();
                try
                {
                    var r = new Random(step.Seed);
                    var clinic = r.Next(2) == 0 ? first : second;
                    var existing = booked.ToArray();
                    var started = Stopwatch.GetTimestamp();
                    HttpResponseMessage response;
                    string label;
                    if (step.Kind < 7 || existing.Length == 0)
                    {
                        label = "create";
                        response = await Send(
                            clinic.Client,
                            HttpMethod.Post,
                            "/api/appointments",
                            new
                            {
                                patientId = patients[r.Next(patients.Length)],
                                serviceId = clinic.Services[r.Next(clinic.Services.Length)],
                                practitionerId = clinic.Practitioners[r.Next(clinic.Practitioners.Length)],
                                startsAt = Slot(r),
                            },
                            Guid.NewGuid().ToString()
                        );
                        if (response.StatusCode == HttpStatusCode.Created)
                        {
                            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
                            booked.Add(
                                new Booked(
                                    body.GetProperty("id").GetGuid(),
                                    body.GetProperty("version").GetInt32(),
                                    clinic
                                )
                            );
                        }
                    }
                    else
                    {
                        var target = existing[r.Next(existing.Length)];
                        label = step.Kind < 9 ? "reschedule" : "cancel";
                        response =
                            label == "reschedule"
                                ? await Send(
                                    target.Clinic.Client,
                                    HttpMethod.Post,
                                    $"/api/appointments/{target.Id}/reschedule",
                                    new { startsAt = Slot(r), durationMinutes = r.Next(2) == 0 ? 30 : 45 },
                                    version: target.Version
                                )
                                : await Send(
                                    target.Clinic.Client,
                                    HttpMethod.Post,
                                    $"/api/appointments/{target.Id}/cancel",
                                    null,
                                    version: target.Version
                                );
                    }

                    latencies.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                    statuses.AddOrUpdate($"{label} {(int)response.StatusCode}", 1, (_, n) => n + 1);
                    var status = (int)response.StatusCode;
                    if (status >= 500)
                    {
                        failures.Add($"{label}: {status} {await response.Content.ReadAsStringAsync()}");
                    }
                    else if (response.StatusCode == HttpStatusCode.Conflict)
                    {
                        var detail = (await response.Content.ReadFromJsonAsync<JsonElement>())
                            .GetProperty("title")
                            .GetString();
                        if (!Explained.Contains(detail))
                        {
                            failures.Add($"{label}: 409 sem causa de agenda: {detail}");
                        }
                    }
                    else if (status is not (200 or 201 or 412))
                    {
                        failures.Add($"{label}: {status} {await response.Content.ReadAsStringAsync()}");
                    }
                }
                finally
                {
                    gate.Release();
                }
            })
        );

        var elapsed = clock.Elapsed;
        var sorted = latencies.Order().ToArray();
        output.WriteLine(
            $"{Operations} operações, paralelismo {Parallelism}: {elapsed.TotalSeconds:0.0} s, "
                + $"{Operations / elapsed.TotalSeconds:0} op/s, p50 {sorted[sorted.Length / 2]:0} ms, p95 {sorted[(int)(sorted.Length * 0.95)]:0} ms"
        );
        foreach (var (key, count) in statuses.OrderBy(x => x.Key))
        {
            output.WriteLine($"  {key}: {count}");
        }

        Assert.True(failures.IsEmpty, string.Join(Environment.NewLine, failures.Take(20)));
        Assert.True(
            statuses.Where(x => x.Key.StartsWith("create 201")).Sum(x => x.Value) >= 20,
            "O cenário tem de criar marcações suficientes para ser significativo."
        );
        Assert.True(statuses.Keys.Any(k => k.EndsWith(" 409")), "O cenário tem de provocar conflitos reais.");
        Assert.Equal(0L, await Violations());
        await Task.Delay(1500); // cumulative statistics are flushed asynchronously
        Assert.Equal(deadlocksBefore, await Deadlocks());
    }

    // The travel buffer is the one rule enforced by the application rather than a database constraint
    // (it is serialized by the staff-member lock). Hammer exactly that: one staff member, two clinics,
    // requests 15 minutes apart, all in parallel.
    [PostgresFact]
    public async Task Shared_staff_member_never_gets_bookings_closer_than_the_travel_buffer_between_clinics()
    {
        var (first, second) = await Seed();
        var patients = await Patients(first.Client, 24);
        var results = await Task.WhenAll(
            Enumerable
                .Range(0, 24)
                .Select(i =>
                {
                    var clinic = i % 2 == 0 ? first : second;
                    return Send(
                        clinic.Client,
                        HttpMethod.Post,
                        "/api/appointments",
                        new
                        {
                            patientId = patients[i],
                            serviceId = clinic.Services[0],
                            practitionerId = clinic.Practitioners[0],
                            startsAt = DateTimeOffset
                                .Parse($"{Day}T13:00:00Z")
                                .AddMinutes(15 * (i / 2))
                                .ToString("O"),
                        },
                        Guid.NewGuid().ToString()
                    );
                })
        );
        Assert.All(
            results,
            r =>
                Assert.True(
                    r.StatusCode is HttpStatusCode.Created or HttpStatusCode.Conflict,
                    r.StatusCode.ToString()
                )
        );
        Assert.Contains(results, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(0L, await Violations());
    }

    // Locks are per practitioner, staff member and patient: independent bookings must run in parallel, not
    // queue behind one clinic-wide lock. Every one of them succeeds and the throughput is reported.
    [PostgresFact]
    public async Task Independent_bookings_proceed_in_parallel_without_refusals()
    {
        var client = fixture.Client();
        var clinic = await SeedClinic(client, "admin", fixture.ClinicId, 40);
        var patients = await Patients(client, 400);
        await client.GetAsync("/api/auth/csrf");
        var latencies = new ConcurrentBag<double>();
        using var gate = new SemaphoreSlim(Parallelism);
        var clock = Stopwatch.StartNew();
        var results = await Task.WhenAll(
            Enumerable
                .Range(0, 400)
                .Select(async i =>
                {
                    await gate.WaitAsync();
                    try
                    {
                        var started = Stopwatch.GetTimestamp();
                        var response = await Send(
                            client,
                            HttpMethod.Post,
                            "/api/appointments",
                            new
                            {
                                patientId = patients[i],
                                serviceId = clinic.Services[0],
                                practitionerId = clinic.Practitioners[i % 40],
                                // 10 bookings per practitioner, back to back on one day.
                                startsAt = DateTimeOffset
                                    .Parse("2031-06-02T08:00:00Z")
                                    .AddMinutes(30 * (i / 40))
                                    .ToString("O"),
                            },
                            Guid.NewGuid().ToString()
                        );
                        latencies.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                        return response.StatusCode;
                    }
                    finally
                    {
                        gate.Release();
                    }
                })
        );
        var sorted = latencies.Order().ToArray();
        output.WriteLine(
            $"400 marcações independentes, paralelismo {Parallelism}: {clock.Elapsed.TotalSeconds:0.0} s, "
                + $"{400 / clock.Elapsed.TotalSeconds:0} marcações/s, p50 {sorted[200]:0} ms, p95 {sorted[380]:0} ms"
        );
        Assert.All(results, status => Assert.Equal(HttpStatusCode.Created, status));
        Assert.Equal(0L, await Violations());
    }

    private static string Slot(Random r)
    {
        return DateTimeOffset.Parse($"{Day}T09:00:00Z").AddMinutes(15 * r.Next(12)).ToString("O");
    }

    // Any pair of active appointments that shares a practitioner, a patient or a staff member and overlaps,
    // or that shares a staff member across clinics without the travel buffer between them.
    private async Task<long> Violations()
    {
        await using var connection = new NpgsqlConnection(fixture.Connection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            $$"""
            WITH active AS (
              SELECT * FROM "Appointments"
              WHERE "Status" IN ('Scheduled','Confirmed','Completed') AND "StartsAt" >= '{{Day}}' AND "StartsAt" < '{{Day}}'::date + 1)
            SELECT count(*) FROM active a JOIN active b ON a."Id" < b."Id"
            WHERE (tstzrange(a."StartsAt", a."EndsAt", '[)') && tstzrange(b."StartsAt", b."EndsAt", '[)')
                AND ((a."ClinicId" = b."ClinicId" AND a."PractitionerId" = b."PractitionerId")
                  OR (a."OrganizationId" = b."OrganizationId" AND a."PatientId" = b."PatientId")
                  OR (a."StaffMemberId" IS NOT NULL AND a."StaffMemberId" = b."StaffMemberId")))
              OR (a."StaffMemberId" IS NOT NULL AND a."StaffMemberId" = b."StaffMemberId" AND a."ClinicId" <> b."ClinicId"
                AND tstzrange(a."StartsAt" - interval '{{TravelBuffer}} minutes', a."EndsAt" + interval '{{TravelBuffer}} minutes', '[)')
                    && tstzrange(b."StartsAt", b."EndsAt", '[)'))
            """,
            connection
        );
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private async Task<long> Deadlocks()
    {
        await using var connection = new NpgsqlConnection(fixture.Connection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT deadlocks FROM pg_stat_database WHERE datname = current_database()",
            connection
        );
        return (long)(await command.ExecuteScalarAsync())!;
    }

    // Clinic 1 (fixture) and clinic 2 belong to the same organization. Staff member A works in both clinics
    // with a 30-minute travel buffer; staff member B only in clinic 1; the other practitioners are unlinked.
    private async Task<(Clinic First, Clinic Second)> Seed()
    {
        var secondId = Guid.NewGuid();
        Guid organization;
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            organization = await db
                .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
                .Select(x => x.OrganizationId)
                .SingleAsync();
            db.Clinics.Add(new GabineteFlow.Domain.Entities.Clinic(secondId, "Segundo gabinete"));
            db.ClinicOrganizations.Add(new ClinicOrganization(secondId, organization));
            await db.SaveChangesAsync();
        }

        var host = new TestFactory(fixture.Connection, secondId, fixture.Xd);
        var username = "stress-" + Guid.NewGuid().ToString("N")[..8];
        await Setup.BootstrapAsync(
            host.Services,
            new ConfigurationBuilder()
                .AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["Setup:Username"] = username,
                        ["Setup:Password"] = fixture.Password,
                    }
                )
                .Build(),
            secondId
        );

        var first = await SeedClinic(fixture.Client(), "admin", fixture.ClinicId, 4);
        var second = await SeedClinic(
            host.CreateClient(
                new WebApplicationFactoryClientOptions
                {
                    BaseAddress = new Uri("https://localhost"),
                    AllowAutoRedirect = false,
                }
            ),
            username,
            secondId,
            3
        );

        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            StaffMember Staff(string name)
            {
                var user = new AppUser
                {
                    UserName = "staff-" + Guid.NewGuid().ToString("N"),
                    ClinicId = fixture.ClinicId,
                };
                var staff = new StaffMember(organization, user.Id, name, TravelBuffer);
                db.AddRange(user, staff);
                return staff;
            }

            var shared = Staff("Colaborador partilhado");
            var local = Staff("Colaborador local");
            var reassigned = new[]
            {
                first.Practitioners[0],
                second.Practitioners[0],
                first.Practitioners[1],
            };
            await db
                .PractitionerStaffLinks.Where(x => reassigned.Contains(x.PractitionerId))
                .ExecuteDeleteAsync();
            db.AddRange(
                new PractitionerStaffLink(first.Id, first.Practitioners[0], organization, shared.Id),
                new PractitionerStaffLink(second.Id, second.Practitioners[0], organization, shared.Id),
                new PractitionerStaffLink(first.Id, first.Practitioners[1], organization, local.Id)
            );
            await db.SaveChangesAsync();
        }

        return (first, second);
    }

    private async Task<Clinic> SeedClinic(HttpClient client, string username, Guid id, int practitioners)
    {
        using var login = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username, password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        var people = new Guid[practitioners];
        for (var i = 0; i < practitioners; i++)
        {
            people[i] = await FixtureStaffProvisioning.PractitionerAsync(fixture, $"Profissional {i}", id);
        }

        var services = new[]
        {
            await Created(
                await Send(
                    client,
                    HttpMethod.Post,
                    "/api/services",
                    new
                    {
                        name = "Consulta 30",
                        durationMinutes = 30,
                        price = 20,
                    }
                )
            ),
            await Created(
                await Send(
                    client,
                    HttpMethod.Post,
                    "/api/services",
                    new
                    {
                        name = "Consulta 45",
                        durationMinutes = 45,
                        price = 30,
                    }
                )
            ),
        };
        return new Clinic(client, id, people, services);
    }

    private static async Task<Guid[]> Patients(HttpClient client, int count)
    {
        var result = new Guid[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = await Created(
                await Send(client, HttpMethod.Post, "/api/patients", new { name = $"Paciente stress {i}" })
            );
        }

        return result;
    }

    private static async Task<HttpResponseMessage> Send(
        HttpClient client,
        HttpMethod method,
        string url,
        object? body,
        string? key = null,
        int? version = null
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        var request = new HttpRequestMessage(method, url)
        {
            Content = body is null ? null : JsonContent.Create(body),
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        if (version is not null)
        {
            request.Headers.Add("If-Match", $"\"{version}\"");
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
