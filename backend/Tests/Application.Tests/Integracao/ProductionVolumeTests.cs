using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Npgsql;
using Xunit.Abstractions;

namespace GabineteFlow.Application.Tests.Integracao;

/// <summary>Runs only with GABINETEFLOW_VOLUME=1: it loads several years of production volume (minutes).</summary>
public sealed class VolumeFactAttribute : FactAttribute
{
    public VolumeFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(TestPostgres.ConnectionString))
            Skip = "Configure GABINETEFLOW_TEST_POSTGRES.";
        else if (Environment.GetEnvironmentVariable("GABINETEFLOW_VOLUME") != "1")
            Skip = "Teste de volume: defina GABINETEFLOW_VOLUME=1 para executar.";
    }
}

// Years of production in one database: a large organization (20 practitioners, 50k patients, ~600k appointments,
// cash and audit history) plus 200 other organizations (~1M appointments). Every everyday endpoint of the large
// clinic must stay fast and must not scan any of the big tables in full — the symptom of a system that slows
// down a little more every month until it falls over.
public sealed class ProductionVolumeTests(PostgresFixture fixture, ITestOutputHelper output)
    : IClassFixture<PostgresFixture>
{
    private const int Practitioners = 20;
    private const int Patients = 50_000;
    private const int SlotsPerPractitioner = 30_000;
    private const int OtherClinics = 200;
    private static readonly string[] BigTables =
    [
        "Appointments",
        "Patients",
        "AuditEntries",
        "IdempotencyRecords",
        "CashMovements",
    ];

    [VolumeFact]
    public async Task Everyday_endpoints_stay_fast_and_never_scan_big_tables_with_years_of_data()
    {
        var seeding = Stopwatch.StartNew();
        await Seed();
        output.WriteLine($"Dados carregados em {seeding.Elapsed.TotalMinutes:0.0} min: {await Volumes()}");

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
        var today = DateTime.UtcNow.Date;
        string Day(int offset) => today.AddDays(offset).ToString("yyyy-MM-dd");
        var practitioner = Uuid($"vp:0");
        var service = Uuid("vs:0");
        var patient = Uuid("vpat:7");
        var bookingSlot = 0;

        var endpoints = new (string Name, Func<Task<HttpResponseMessage>> Call)[]
        {
            ("Sessão (/auth/me)", () => client.GetAsync("/api/auth/me")),
            (
                "Agenda do dia",
                () => client.GetAsync($"/api/appointments?from={Day(0)}T00:00:00Z&to={Day(1)}T00:00:00Z")
            ),
            (
                "Agenda partilhada (semana)",
                () => client.GetAsync($"/api/agenda/team?from={Day(0)}T00:00:00Z&to={Day(7)}T00:00:00Z")
            ),
            (
                "Horários livres (1 dia)",
                () =>
                    client.GetAsync(
                        $"/api/availability/slots?practitionerId={practitioner}&serviceId={service}&from={Day(0)}T00:00:00Z&to={Day(1)}T00:00:00Z"
                    )
            ),
            (
                "Nova marcação",
                () =>
                    Send(
                        client,
                        HttpMethod.Post,
                        "/api/appointments",
                        new
                        {
                            patientId = Uuid($"vpat:{40_000 + bookingSlot}"),
                            serviceId = service,
                            practitionerId = practitioner,
                            startsAt = today
                                .AddDays(120)
                                .AddMinutes(30 * bookingSlot++)
                                .ToString("yyyy-MM-ddTHH:mm:ssZ"),
                        },
                        Guid.NewGuid().ToString()
                    )
            ),
            (
                "Pesquisa de pacientes por nome",
                () => client.GetAsync("/api/patients/page?query=Silva&page=1&pageSize=10")
            ),
            (
                "Pesquisa de pacientes por NIF",
                () => client.GetAsync("/api/patients/page?query=500012345&page=1&pageSize=10")
            ),
            ("Ficha do paciente", () => client.GetAsync($"/api/patients/{patient}")),
            (
                "Histórico do paciente",
                () => client.GetAsync($"/api/patients/{patient}/appointments?page=1&pageSize=20")
            ),
            ("Caixa do dia", () => client.GetAsync($"/api/cash-register/summary?date={Day(0)}")),
            (
                "Relatório de atividade (mês)",
                () =>
                    client.GetAsync($"/api/reports/activity?from={Day(-30)}T00:00:00Z&to={Day(0)}T00:00:00Z")
            ),
        };

        var report = new StringBuilder(
            "| Endpoint | p50 ms | p95 ms | Leituras completas de tabelas grandes |\n|---|---|---|---|\n"
        );
        var problems = new List<string>();
        foreach (var (name, call) in endpoints)
        {
            for (var i = 0; i < 2; i++)
                (await call()).Dispose(); // warm-up: JIT, plans, caches
            var before = await SequentialScans();
            var times = new List<double>();
            for (var i = 0; i < 15; i++)
            {
                var started = Stopwatch.GetTimestamp();
                using var response = await call();
                times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                if (!response.IsSuccessStatusCode)
                    problems.Add(
                        $"{name}: HTTP {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}"
                    );
            }
            var after = await SequentialScans();
            var scans = BigTables
                .Select(t => (Table: t, Count: after[t] - before[t]))
                .Where(x => x.Count > 0)
                .ToArray();
            times.Sort();
            var (p50, p95) = (times[7], times[14]);
            report.AppendLine(
                $"| {name} | {p50:0} | {p95:0} | {(scans.Length == 0 ? "0" : string.Join(", ", scans.Select(s => $"{s.Table} ×{s.Count}")))} |"
            );
            if (scans.Length > 0)
                problems.Add($"{name}: leitura completa de {string.Join(", ", scans.Select(s => s.Table))}");
            if (p95 > 500)
                problems.Add($"{name}: p95 {p95:0} ms");
        }
        output.WriteLine(report.ToString());
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems.Distinct()));
    }

    private static Guid Uuid(string seed) =>
        Guid.Parse(
            Convert.ToHexString(System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes(seed)))
        );

    // Postgres builds the same uuid from md5(seed)::uuid, so C# and SQL agree on generated ids.
    private async Task Seed()
    {
        await using var connection = new NpgsqlConnection(fixture.Connection);
        await connection.OpenAsync();
        var clinic = fixture.ClinicId;
        await Execute(
            connection,
            $$"""
            CREATE TEMP TABLE names AS SELECT ARRAY['Maria','João','Ana','Pedro','Rita','Luís','Sofia','Tiago','Inês','Rui'] AS f,
              ARRAY['Silva','Santos','Ferreira','Pereira','Oliveira','Costa','Rodrigues','Martins','Sousa','Gomes'] AS l;
            CREATE TEMP TABLE big AS SELECT "OrganizationId" AS org FROM "ClinicOrganizations" WHERE "ClinicId" = '{{clinic}}';

            -- Large organization: the clinic used by the API under test.
            INSERT INTO "Practitioners" ("Id","ClinicId","Name","Active","Version")
              SELECT md5('vp:'||p)::uuid, '{{clinic}}', 'Profissional '||p, true, 1 FROM generate_series(0, {{Practitioners
                - 1}}) p;
            INSERT INTO "Services" ("Id","ClinicId","Name","DurationMinutes","Price","Active","Version")
              VALUES (md5('vs:0')::uuid, '{{clinic}}', 'Consulta', 30, 35, true, 1);
            INSERT INTO "Patients" ("Id","OrganizationId","Name","TaxNumber","Phone","Active","CreatedAt","Version")
              SELECT md5('vpat:'||i)::uuid, (SELECT org FROM big), n.f[1 + i % 10]||' '||n.l[1 + (i / 10) % 10]||' '||i,
                (500000000 + i)::text, (910000000 + i)::text, true, now(), 1
              FROM generate_series(0, {{Patients - 1}}) i, names n;
            -- ~600k consecutive 30-minute appointments ending two months ahead; patient chosen so that no patient
            -- is ever in two places at the same time.
            INSERT INTO "Appointments" ("Id","ClinicId","OrganizationId","PatientId","ServiceId","PractitionerId",
                "StartsAt","EndsAt","ExpectedPrice","ServiceName","Status","Version")
              SELECT gen_random_uuid(), '{{clinic}}', (SELECT org FROM big), md5('vpat:'||((s * {{Practitioners}} + p) % {{Patients}}))::uuid,
                md5('vs:0')::uuid, md5('vp:'||p)::uuid, t, t + interval '30 minutes', 35, 'Consulta',
                CASE WHEN t < now() THEN 'Completed' ELSE 'Scheduled' END, 1
              FROM generate_series(0, {{Practitioners - 1}}) p,
                -- Working days 08:00–20:00 (24 slots), ~3.4 years ending two months ahead.
                LATERAL (SELECT s, date_trunc('day', now()) + interval '60 days' - (({{SlotsPerPractitioner
                - 1}} - s) / 24 + 1) * interval '1 day'
                                   + interval '8 hours' + (s % 24) * interval '30 minutes' AS t
                         FROM generate_series(0, {{SlotsPerPractitioner - 1}}) s) slots;
            INSERT INTO "CashMovements" ("Id","ClinicId","OrganizationId","AppointmentId","PatientId","Type","Method","Amount","Description","CreatedAt","CreatedBy")
              SELECT gen_random_uuid(), '{{clinic}}', (SELECT org FROM big), NULL, NULL, 'Income', 'Cash', 35, 'Histórico', now() - (i * interval '5 minutes'), 'admin'
              FROM generate_series(1, 300000) i;
            INSERT INTO "AuditEntries" ("Id","ClinicId","ActorId","Action","ResourceId","At")
              SELECT gen_random_uuid(), '{{clinic}}', 'admin', 'Appointment.Created', gen_random_uuid(), now() - (i * interval '1 minute')
              FROM generate_series(1, 1000000) i;

            -- 200 other organizations: noise every query must ignore without scanning.
            INSERT INTO "Clinics" ("Id","Name","TimeZone") SELECT md5('vc:'||c)::uuid, 'Clínica '||c, 'Europe/Lisbon' FROM generate_series(1, {{OtherClinics}}) c;
            INSERT INTO "ClinicOrganizations" ("ClinicId","OrganizationId") SELECT md5('vc:'||c)::uuid, md5('vo:'||c)::uuid FROM generate_series(1, {{OtherClinics}}) c;
            INSERT INTO "Practitioners" ("Id","ClinicId","Name","Active","Version")
              SELECT md5('vcp:'||c||':'||p)::uuid, md5('vc:'||c)::uuid, 'P'||p, true, 1 FROM generate_series(1, {{OtherClinics}}) c, generate_series(0, 4) p;
            INSERT INTO "Services" ("Id","ClinicId","Name","DurationMinutes","Price","Active","Version")
              SELECT md5('vcs:'||c)::uuid, md5('vc:'||c)::uuid, 'S', 30, 30, true, 1 FROM generate_series(1, {{OtherClinics}}) c;
            INSERT INTO "Patients" ("Id","OrganizationId","Name","TaxNumber","Active","CreatedAt","Version")
              SELECT md5('vcpat:'||c||':'||i)::uuid, md5('vo:'||c)::uuid, n.f[1 + i % 10]||' '||n.l[1 + (i / 10) % 10], (500000000 + i)::text, true, now(), 1
              FROM generate_series(1, {{OtherClinics}}) c, generate_series(0, 999) i, names n;
            INSERT INTO "Appointments" ("Id","ClinicId","OrganizationId","PatientId","ServiceId","PractitionerId",
                "StartsAt","EndsAt","ExpectedPrice","ServiceName","Status","Version")
              SELECT gen_random_uuid(), md5('vc:'||c)::uuid, md5('vo:'||c)::uuid, md5('vcpat:'||c||':'||((s * 5 + p) % 1000))::uuid,
                md5('vcs:'||c)::uuid, md5('vcp:'||c||':'||p)::uuid, t, t + interval '30 minutes', 30, 'S',
                CASE WHEN t < now() THEN 'Completed' ELSE 'Scheduled' END, 1
              FROM generate_series(1, {{OtherClinics}}) c, generate_series(0, 4) p,
                LATERAL (SELECT s, date_trunc('day', now()) + interval '30 days' - ((999 - s) / 24 + 1) * interval '1 day'
                                   + interval '8 hours' + (s % 24) * interval '30 minutes' AS t FROM generate_series(0, 999) s) slots;
            ANALYZE;
            """
        );
    }

    private async Task<string> Volumes()
    {
        await using var connection = new NpgsqlConnection(fixture.Connection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT string_agg(relname || ' ' || n_live_tup, ', ' ORDER BY relname) FROM pg_stat_user_tables WHERE relname = ANY(@t)",
            connection
        );
        command.Parameters.AddWithValue("t", BigTables);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    // Cumulative statistics are flushed when a backend exits: close the pooled API connections first.
    private async Task<Dictionary<string, long>> SequentialScans()
    {
        NpgsqlConnection.ClearAllPools();
        await Task.Delay(400);
        await using var connection = new NpgsqlConnection(fixture.Connection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT relname, coalesce(seq_scan, 0) FROM pg_stat_user_tables WHERE relname = ANY(@t)",
            connection
        );
        command.Parameters.AddWithValue("t", BigTables);
        var result = BigTables.ToDictionary(t => t, _ => 0L);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            result[reader.GetString(0)] = reader.GetInt64(1);
        return result;
    }

    private static async Task Execute(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 1800 };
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
            request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }
}
