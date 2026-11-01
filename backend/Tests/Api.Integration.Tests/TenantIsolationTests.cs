using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Access;
using GabineteFlow.Infrastructure.Migrations;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace GabineteFlow.Api.Integration.Tests;

// Two organizations in one database. Tenant A must never read or change tenant B's rows,
// whether the barrier is the EF query filter, PostgreSQL row-level security or the HTTP API.
public sealed class TenantIsolationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private sealed record Tenant(
        Guid Clinic,
        Guid Organization,
        HttpClient Client,
        string Marker,
        Guid Patient,
        Guid Service,
        Guid Practitioner,
        Guid CatalogType,
        Guid Appointment,
        Guid ClinicalRecord,
        Guid CashMovement
    )
    {
        public IEnumerable<Guid> Ids =>
            [Clinic, Patient, Service, Practitioner, CatalogType, Appointment, ClinicalRecord, CashMovement];
    }

    // Tables created after TenantRowLevelSecurity carry their policy in their own migration.
    private static readonly string[] ProtectedByLaterMigrations =
    [
        "OnlineBookingSettings",
        "WaitlistEntries",
        "PublicBookingSubmissions",
        "MessageTemplates",
        "CommunicationSettings",
        "recipient_preferences",
        "CashClosures",
        "CashOpenings",
        "ArticleFamilies",
        "Articles",
        "Sales",
        "SaleLines",
    ];

    private static readonly string[] CommunicationsTables =
    [
        "outbox_messages",
        "recipient_preferences",
        "MessageTemplates",
        "CommunicationSettings",
    ];

    // Identity lookup by username happens before any tenant is known; AspNetUsers holds no clinical data.
    // Platform ledgers of the communications module (SMS credits, recipient reservations) are written only by
    // the module on its own connections, across organizations, exactly like the admin schema they came from.
    private static readonly string[] UnscopedTables =
    [
        "AspNetUsers",
        "ClinicOrganizations",
        "sms_wallets",
        "sms_ledger",
        "communication_reservations",
    ];

    [Fact]
    public void Every_tenant_owned_entity_has_the_tenant_query_filter_and_a_row_level_security_policy()
    {
        using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql("Host=unused;Database=unused;Username=unused")
                .Options
        );
        var protectedTables = TenantRowLevelSecurity
            .OrganizationTables.Concat(TenantRowLevelSecurity.ClinicTables)
            .Append("Clinics")
            .Concat(ProtectedByLaterMigrations)
            .ToHashSet();
        var tenantTypes = db.Model.GetEntityTypes().Where(IsTenantOwned).ToArray();
        Assert.NotEmpty(tenantTypes);
        foreach (var type in tenantTypes)
        {
            Assert.True(
                type.GetDeclaredQueryFilters().Any(f => f.Key == ApplicationDbContext.OrganizationFilter),
                $"{type.ClrType.Name} não tem o filtro {ApplicationDbContext.OrganizationFilter}."
            );
            var table = type.GetTableName()!;
            Assert.True(
                table == "ClinicOrganizations" || protectedTables.Contains(table),
                $"{table} não tem política RLS em TenantRowLevelSecurity."
            );
        }
    }

    [PostgresFact]
    public async Task Database_enables_row_level_security_on_every_table_with_tenant_columns()
    {
        await using var connection = new NpgsqlConnection(fixture.Connection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT DISTINCT c.relname, c.relrowsecurity FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace AND n.nspname IN ('public', 'communications')
            JOIN information_schema.columns col ON col.table_schema = n.nspname AND col.table_name = c.relname
            WHERE c.relkind = 'r' AND (col.column_name IN ('ClinicId', 'OrganizationId') OR c.relname = 'Clinics')
            """,
            connection
        );
        var tables = new List<(string Name, bool Rls)>();
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync())
                tables.Add((reader.GetString(0), reader.GetBoolean(1)));
        Assert.Contains(tables, t => t.Name == "ClinicalRecords");
        Assert.Contains(tables, t => t.Name == "outbox_messages");
        foreach (var (name, rls) in tables.Where(t => !UnscopedTables.Contains(t.Name)))
            Assert.True(rls, $"{name} não tem row-level security ativa.");
    }

    [PostgresFact]
    public async Task Ef_query_filters_return_only_rows_of_the_current_organization()
    {
        var (a, b) = await Tenants();
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var tenantScope = scope.ServiceProvider.GetRequiredService<OrganizationDataScope>();
        var types = db.Model.GetEntityTypes().Where(IsTenantOwned).Select(t => t.ClrType).ToArray();

        // Sanity: without a tenant the foreign rows exist, so the assertions below can fail.
        var systemOwners = await AllOwners(db, types);
        foreach (
            var table in new[]
            {
                "Patients",
                "Appointments",
                "ClinicalRecords",
                "CashMovements",
                "CustomerReferences",
                "Services",
                "Practitioners",
                "CatalogTypes",
                "AuditEntries",
                "IdempotencyRecords",
                "Clinics",
            }
        )
            Assert.Contains(systemOwners, o => o.Table == table && Owns(b, o));

        using (tenantScope.BeginOrganization(a.Organization))
        {
            db.ChangeTracker.Clear();
            var visible = await AllOwners(db, types);
            Assert.Contains(visible, o => o.Table == "Patients" && Owns(a, o));
            var leaked = visible.Where(o => !Owns(a, o)).Select(o => o.Table).Distinct().ToArray();
            Assert.True(
                leaked.Length == 0,
                "Linhas de outra organização visíveis em: " + string.Join(", ", leaked)
            );
            Assert.Null(await db.Patients.FindAsync(b.Patient));
            Assert.False(await db.ClinicalRecords.AnyAsync(x => x.Id == b.ClinicalRecord));
        }
    }

    [PostgresFact]
    public async Task Http_api_never_returns_or_changes_another_organizations_data()
    {
        var (a, b) = await Tenants();
        var endpoints = fixture
            .Factory.Services.GetRequiredService<EndpointDataSource>()
            .Endpoints.OfType<RouteEndpoint>()
            .Select(e =>
                (
                    Pattern: e.RoutePattern.RawText ?? "",
                    Methods: e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []
                )
            )
            // XD endpoints read the external billing system (a test double here), not tenant rows.
            .Where(e =>
                e.Pattern.StartsWith("api/", StringComparison.Ordinal)
                && !e.Pattern.Contains("**")
                && !e.Pattern.StartsWith("api/auth/", StringComparison.Ordinal)
                && !e.Pattern.StartsWith("api/integrations/xd", StringComparison.Ordinal)
            )
            .ToArray();
        Assert.Contains(endpoints, e => e.Pattern.Contains("clinical-records"));
        var foreign = b.Ids.Select(id => id.ToString()).Append(b.Marker).ToArray();
        var failures = new List<string>();

        foreach (var (pattern, methods) in endpoints)
        {
            var parameters = Regex.Matches(pattern, "\\{[^}]+\\}").Count;
            foreach (var id in parameters == 0 ? [Guid.Empty] : b.Ids)
            {
                // Secondary parameters get the matching foreign record; {id} takes every foreign id.
                var path =
                    "/"
                    + Regex.Replace(
                        pattern,
                        "\\{(\\w+)[^}]*\\}",
                        m =>
                            (
                                m.Groups[1].Value switch
                                {
                                    "recordId" => b.ClinicalRecord,
                                    "establishmentId" => b.Clinic,
                                    "practitionerId" when parameters > 1 => b.Practitioner,
                                    _ => id,
                                }
                            ).ToString()
                    );
                foreach (var method in methods)
                {
                    if (method == "GET")
                    {
                        foreach (var query in Queries(b))
                        {
                            using var response = await a.Client.GetAsync(path + query);
                            // Error bodies may echo the requested path; only returned data counts as a leak.
                            var body = (await response.Content.ReadAsStringAsync()).Replace(
                                path,
                                "",
                                StringComparison.OrdinalIgnoreCase
                            );
                            if (
                                response.StatusCode == HttpStatusCode.InternalServerError
                                || foreign.Any(f => body.Contains(f, StringComparison.OrdinalIgnoreCase))
                            )
                                failures.Add(
                                    $"GET {path}{query}: {(int)response.StatusCode} {body[..Math.Min(body.Length, 200)]}"
                                );
                        }
                    }
                    else if (parameters > 0)
                    {
                        using var response = await Send(a.Client, new HttpMethod(method), path, Hijack(b));
                        if (
                            response.IsSuccessStatusCode
                            || response.StatusCode == HttpStatusCode.InternalServerError
                        )
                            failures.Add(
                                $"{method} {path}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}"
                            );
                    }
                }
            }
        }

        // Creating work for A that references B's records must be refused too.
        foreach (
            var (path, body) in new (string, object)[]
            {
                (
                    "/api/appointments",
                    new
                    {
                        patientId = b.Patient,
                        serviceId = b.Service,
                        practitionerId = b.Practitioner,
                        startsAt = "2030-01-08T09:00:00Z",
                    }
                ),
                (
                    "/api/cash-register/movements",
                    new CreateCashMovement(
                        b.Appointment,
                        b.Patient,
                        CashMovementType.Income,
                        PaymentMethod.Cash,
                        1,
                        "Hijack"
                    )
                ),
            }
        )
        {
            using var response = await Send(a.Client, HttpMethod.Post, path, body);
            if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.InternalServerError)
                failures.Add(
                    $"POST {path}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}"
                );
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(b.Marker + " paciente", (await db.Patients.SingleAsync(x => x.Id == b.Patient)).Name);
        Assert.Equal(
            AppointmentStatus.Scheduled,
            (await db.Appointments.SingleAsync(x => x.Id == b.Appointment)).Status
        );
        Assert.Equal(
            b.Marker + " registo",
            (await db.ClinicalRecords.SingleAsync(x => x.Id == b.ClinicalRecord)).Title
        );
        Assert.False(
            await db.CashMovements.AnyAsync(x => x.PatientId == b.Patient && x.ClinicId == a.Clinic)
        );
    }

    [PostgresFact]
    public async Task Row_level_security_isolates_the_runtime_role_even_without_ef_filters_and_the_app_still_works()
    {
        var (a, b) = await Tenants();
        var login = "gf_rls_test_" + Guid.NewGuid().ToString("N")[..12];
        var password = $"Rls!{Guid.NewGuid():N}";
        var database = new NpgsqlConnectionStringBuilder(fixture.Connection).Database!;
        await using (var owner = new NpgsqlConnection(fixture.Connection))
        {
            await owner.OpenAsync();
            await Execute(owner, await File.ReadAllTextAsync(RuntimeRoleScript()));
            await Execute(
                owner,
                $"""
                CREATE ROLE "{login}" LOGIN PASSWORD '{password}' NOSUPERUSER NOBYPASSRLS IN ROLE gabineteflow_runtime;
                GRANT CONNECT ON DATABASE "{database}" TO "{login}";
                """
            );
        }
        var restricted = new NpgsqlConnectionStringBuilder(fixture.Connection)
        {
            Username = login,
            Password = password,
            Pooling = false,
        }.ConnectionString;
        try
        {
            await using (var connection = new NpgsqlConnection(restricted))
            {
                await connection.OpenAsync();
                // The communications module's tables live in their own schema, under the same policies and grants.
                var tables = TenantRowLevelSecurity
                    .OrganizationTables.Concat(TenantRowLevelSecurity.ClinicTables)
                    .Append("Clinics")
                    .Concat(["recipient_preferences", "MessageTemplates", "CommunicationSettings"])
                    .Select(table =>
                        CommunicationsTables.Contains(table) ? $"communications.\"{table}\"" : $"\"{table}\""
                    )
                    .ToArray();
                foreach (var table in tables)
                    Assert.Equal(0L, await Scalar(connection, $"SELECT count(*) FROM {table}"));

                await Execute(
                    connection,
                    $"SELECT set_config('app.organization_id', '{a.Organization}', false)"
                );
                Assert.Equal(
                    0L,
                    await Scalar(
                        connection,
                        $"SELECT count(*) FROM \"Patients\" WHERE \"OrganizationId\" <> '{a.Organization}'"
                    )
                );
                Assert.Equal(
                    0L,
                    await Scalar(
                        connection,
                        $"SELECT count(*) FROM \"ClinicalRecords\" WHERE \"Id\" = '{b.ClinicalRecord}'"
                    )
                );
                Assert.Equal(
                    0L,
                    await Scalar(
                        connection,
                        $"SELECT count(*) FROM \"Services\" WHERE \"ClinicId\" = '{b.Clinic}'"
                    )
                );
                Assert.Equal(
                    0L,
                    await Scalar(connection, $"SELECT count(*) FROM \"Clinics\" WHERE \"Id\" = '{b.Clinic}'")
                );
                Assert.True(await Scalar(connection, "SELECT count(*) FROM \"Patients\"") > 0);
                Assert.Equal(
                    0,
                    await Execute(
                        connection,
                        $"UPDATE \"Patients\" SET \"Name\" = 'Hijack' WHERE \"Id\" = '{b.Patient}'"
                    )
                );
                await Assert.ThrowsAsync<PostgresException>(() =>
                    Execute(
                        connection,
                        $"UPDATE \"Patients\" SET \"OrganizationId\" = '{b.Organization}' WHERE \"Id\" = '{a.Patient}'"
                    )
                );

                await Execute(connection, "SELECT set_config('app.tenant_bypass', 'on', false)");
                Assert.Equal(
                    1L,
                    await Scalar(
                        connection,
                        $"SELECT count(*) FROM \"ClinicalRecords\" WHERE \"Id\" = '{b.ClinicalRecord}'"
                    )
                );
            }

            // The real API on the restricted role: own data works, foreign data stays invisible.
            await using var host = new TestFactory(restricted, fixture.ClinicId, fixture.Xd);
            using var client = host.CreateClient(
                new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false }
            );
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
            using var created = await Send(
                client,
                HttpMethod.Post,
                "/api/patients",
                new { name = "RLS paciente" }
            );
            Assert.True(
                created.StatusCode == HttpStatusCode.Created,
                await created.Content.ReadAsStringAsync()
            );
            var own = await client.GetFromJsonAsync<JsonElement>($"/api/patients/{a.Patient}");
            Assert.Equal(a.Patient, own.GetProperty("id").GetGuid());
            Assert.Equal(
                HttpStatusCode.NotFound,
                (await client.GetAsync($"/api/patients/{b.Patient}")).StatusCode
            );
            using var booking = await Send(
                client,
                HttpMethod.Post,
                "/api/appointments",
                new
                {
                    patientId = a.Patient,
                    serviceId = a.Service,
                    practitionerId = a.Practitioner,
                    startsAt = "2030-01-09T09:00:00Z",
                },
                key: Guid.NewGuid().ToString()
            );
            Assert.True(
                booking.StatusCode == HttpStatusCode.Created,
                await booking.Content.ReadAsStringAsync()
            );
            Assert.DoesNotContain(b.Marker, await client.GetStringAsync("/api/patients"));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var owner = new NpgsqlConnection(fixture.Connection);
            await owner.OpenAsync();
            await Execute(owner, $"DROP OWNED BY \"{login}\"; DROP ROLE \"{login}\";");
        }
    }

    private async Task<(Tenant A, Tenant B)> Tenants()
    {
        var a = await Seed(fixture.Client(), "admin", fixture.ClinicId);
        var clinic = Guid.NewGuid();
        var host = new TestFactory(fixture.Connection, clinic, fixture.Xd);
        var username = "tenant-b-" + Guid.NewGuid().ToString("N")[..8];
        var settings = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Setup:Username"] = username,
                    ["Setup:Password"] = fixture.Password,
                }
            )
            .Build();
        await Api.Setup.BootstrapAsync(host.Services, settings, clinic);
        var b = await Seed(
            host.CreateClient(new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false }),
            username,
            clinic
        );
        Assert.NotEqual(a.Organization, b.Organization);
        return (a, b);
    }

    private async Task<Tenant> Seed(HttpClient client, string username, Guid clinic)
    {
        Assert.Equal(
            HttpStatusCode.NoContent,
            (
                await Send(
                    client,
                    HttpMethod.Post,
                    "/api/auth/login",
                    new { username, password = fixture.Password }
                )
            ).StatusCode
        );
        var marker = "Tenant" + Guid.NewGuid().ToString("N")[..10];
        var patient = await Created(
            await Send(client, HttpMethod.Post, "/api/patients", new { name = marker + " paciente" })
        );
        var service = await Created(
            await Send(
                client,
                HttpMethod.Post,
                "/api/services",
                new
                {
                    name = marker + " serviço",
                    durationMinutes = 30,
                    price = 25,
                }
            )
        );
        var practitioner = await FixtureStaffProvisioning.PractitionerAsync(
            fixture,
            marker + " profissional",
            clinic
        );
        var type = await Created(
            await Send(
                client,
                HttpMethod.Post,
                "/api/catalog-types",
                new CreateCatalogType("Service", marker + " tipo")
            )
        );
        var start = new DateTimeOffset(2030, 1, 7, 9, 0, 0, TimeSpan.Zero).AddMinutes(
            Random.Shared.Next(0, 40) * 60
        );
        var appointment = await Created(
            await Send(
                client,
                HttpMethod.Post,
                "/api/appointments",
                new
                {
                    patientId = patient,
                    serviceId = service,
                    practitionerId = practitioner,
                    startsAt = start,
                },
                key: Guid.NewGuid().ToString()
            )
        );
        var record = await Created(
            await Send(
                client,
                HttpMethod.Post,
                $"/api/patients/{patient}/clinical-records",
                new CreateClinicalRecord(
                    appointment,
                    practitioner,
                    ClinicalRecordType.Consultation,
                    marker + " registo",
                    marker + " notas"
                )
            )
        );
        var cash = await Created(
            await Send(
                client,
                HttpMethod.Post,
                "/api/cash-register/movements",
                new CreateCashMovement(
                    appointment,
                    patient,
                    CashMovementType.Income,
                    PaymentMethod.Cash,
                    25,
                    marker + " caixa"
                )
            )
        );
        using var imported = await Send(
            client,
            HttpMethod.Post,
            "/api/patients/import-from-xd",
            new { customerId = Random.Shared.Next(1000, 900000) }
        );
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync());

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var organization = await scope
            .ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .ClinicOrganizations.Where(x => x.ClinicId == clinic)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        return new(
            clinic,
            organization,
            client,
            marker,
            patient,
            service,
            practitioner,
            type,
            appointment,
            record,
            cash
        );
    }

    private static string[] Queries(Tenant foreign) =>
        [
            $"?from=2030-01-07T00:00:00Z&to=2030-01-09T00:00:00Z&date=2030-01-07&query={foreign.Marker}&patientId={foreign.Patient}&practitionerId={foreign.Practitioner}&serviceId={foreign.Service}",
            $"?from=2030-01-07&to=2030-01-08&date=2030-01-07&query={foreign.Marker}",
            "",
        ];

    // Union of the fields accepted by the mutating endpoints, so requests reach the data layer.
    private static object Hijack(Tenant foreign) =>
        new
        {
            name = "Hijack",
            durationMinutes = 45,
            price = 1,
            active = true,
            kind = "Service",
            title = "Hijack",
            notes = "Hijack",
            type = "Consultation",
            practitionerId = foreign.Practitioner,
            startsAt = "2030-01-07T15:00:00Z",
            role = "Admin",
            weeklyHours = Array.Empty<object>(),
            xdCustomerId = 1,
            customerId = 1,
        };

    private sealed record Owner(string Table, Guid? Clinic, Guid? Organization);

    private static bool Owns(Tenant tenant, Owner owner) =>
        owner.Organization.HasValue
            ? owner.Organization == tenant.Organization
            : owner.Clinic == tenant.Clinic;

    private static bool IsTenantOwned(Microsoft.EntityFrameworkCore.Metadata.IEntityType type) =>
        type.GetTableName() is { } table
        && !UnscopedTables.Except(["ClinicOrganizations"]).Contains(table)
        && (
            type.FindProperty("ClinicId") is not null
            || type.FindProperty("OrganizationId") is not null
            || type.ClrType == typeof(Clinic)
        );

    private static async Task<List<Owner>> AllOwners(ApplicationDbContext db, IEnumerable<Type> types)
    {
        var owners = new List<Owner>();
        foreach (var type in types)
        {
            var method = typeof(TenantIsolationTests)
                .GetMethod(
                    nameof(Owners),
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static
                )!
                .MakeGenericMethod(type);
            owners.AddRange(await (Task<List<Owner>>)method.Invoke(null, [db])!);
        }
        return owners;
    }

    private static async Task<List<Owner>> Owners<T>(ApplicationDbContext db)
        where T : class
    {
        var type = db.Model.FindEntityType(typeof(T))!;
        var clinic =
            type.FindProperty("ClinicId") is not null ? "ClinicId"
            : typeof(T) == typeof(Clinic) ? "Id"
            : null;
        var organization = type.FindProperty("OrganizationId") is not null ? "OrganizationId" : null;
        return (await db.Set<T>().ToListAsync())
            .Select(row =>
            {
                var entry = db.Entry(row);
                return new Owner(
                    type.GetTableName()!,
                    clinic is null ? null : (Guid)entry.Property(clinic).CurrentValue!,
                    organization is null ? null : (Guid)entry.Property(organization).CurrentValue!
                );
            })
            .ToList();
    }

    private static async Task<HttpResponseMessage> Send(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body = null,
        string? key = null
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        using var request = new HttpRequestMessage(method, path)
        {
            Content = body is null
                ? null
                : JsonContent.Create(
                    body,
                    options: new JsonSerializerOptions(JsonSerializerDefaults.Web)
                    {
                        Converters =
                        {
                            new System.Text.Json.Serialization.JsonStringEnumConverter(
                                allowIntegerValues: false
                            ),
                        },
                    }
                ),
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        request.Headers.Add("If-Match", "\"1\"");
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

    private static async Task<int> Execute(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> Scalar(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static string RuntimeRoleScript()
    {
        for (
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            directory is not null;
            directory = directory.Parent
        )
        {
            var path = Path.Combine(directory.FullName, "deploy", "vps", "app-runtime-role.sql");
            if (File.Exists(path))
                return path;
        }
        throw new FileNotFoundException("deploy/vps/app-runtime-role.sql");
    }
}
