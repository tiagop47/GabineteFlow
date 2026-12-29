using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;

// Each test class gets its own PostgresFixture (own cloned database), so collections can run in
// parallel; the bound keeps memory and PostgreSQL connections under control on shared machines.
[assembly: CollectionBehavior(MaxParallelThreads = 4)]

namespace GabineteFlow.Tests.Integration;

/// <summary>Timing and pool-clearing suites run alone so parallel classes cannot skew them.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SerialMeasurementCollection
{
    public const string Name = "Serial measurements";
}

public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(TestPostgres.ConnectionString))
        {
            Skip =
                "Configure GABINETEFLOW_TEST_POSTGRES para PostgreSQL de testes (permissão CREATE DATABASE).";
        }
    }
}

public sealed class TestXd : IXdIntegrationService
{
    public Guid ConnectionId { get; } = Guid.NewGuid();
    public bool Unavailable { get; set; }
    public XdCapabilities Capabilities => new(true, true, false);
    public Dictionary<string, DateOnly?> Birthdays { get; } = [];
    public Dictionary<string, IReadOnlyList<XdCustomerBirthday>> BirthdayResponses { get; } = [];
    public XdArticleCatalog? ArticleCatalog { get; set; }

    public Task<XdContactWriteResult> WriteCustomerContactAsync(
        int customerId,
        string customerKey,
        XdContactField field,
        string? expected,
        string value,
        CancellationToken ct
    )
    {
        throw new NotSupportedException();
    }

    public Task<XdArticleCatalog> GetArticleCatalogAsync(CancellationToken ct)
    {
        return Unavailable
            ? throw new XdUnavailableException()
            : Task.FromResult(
                ArticleCatalog ?? new XdArticleCatalog(ConnectionId, [], [], new HashSet<string>(), 0)
            );
    }

    public Task<IReadOnlyList<XdCustomer>> SearchCustomersAsync(
        string query,
        int afterId,
        CancellationToken ct
    )
    {
        throw new NotSupportedException();
    }

    public Task<IReadOnlyList<XdCustomer>> GetAllCustomersAsync(CancellationToken ct)
    {
        return Task.FromResult<IReadOnlyList<XdCustomer>>([]);
    }

    public Task<IReadOnlyList<XdCustomerBirthday>> GetCustomerBirthdaysAsync(
        IReadOnlyCollection<string> customerKeys,
        CancellationToken ct
    )
    {
        return Unavailable
            ? throw new XdUnavailableException()
            : Task.FromResult<IReadOnlyList<XdCustomerBirthday>>(
                customerKeys
                    .Where(x => Birthdays.ContainsKey(x) || BirthdayResponses.ContainsKey(x))
                    .SelectMany(x =>
                        BirthdayResponses.TryGetValue(x, out var response)
                            ? response
                            : [new XdCustomerBirthday(x, Birthdays[x], int.Parse(x[4..]))]
                    )
                    .ToArray()
            );
    }

    public Task<XdCustomer?> GetCustomerAsync(int id, CancellationToken ct)
    {
        if (Unavailable)
        {
            throw new XdUnavailableException();
        }

        return Task.FromResult<XdCustomer?>(
            id == 404
                ? null
                : new XdCustomer(id, $"key-{id}", "Paciente teste XD", null, null, null, id == 410)
        );
    }

    public Task<IReadOnlyList<XdMethodTotal>> GetDailyTotalsAsync(DateOnly date, CancellationToken ct)
    {
        return Task.FromResult<IReadOnlyList<XdMethodTotal>>([]);
    }

    public Task<IReadOnlyList<XdEmployee>> GetEmployeesAsync(CancellationToken ct)
    {
        return Task.FromResult<IReadOnlyList<XdEmployee>>([]);
    }

    public Task<IReadOnlyList<XdEmployeeDailyTotal>> GetDailyTotalsByEmployeeAsync(
        DateOnly date,
        CancellationToken ct
    )
    {
        return Task.FromResult<IReadOnlyList<XdEmployeeDailyTotal>>([]);
    }

    /// <summary>Invoices the fake XD reports; tests add (customer key, XD local day) pairs.</summary>
    public HashSet<XdBilledDay> Billed { get; } = [];

    public Task<IReadOnlyList<XdBilledDay>> GetBilledDaysAsync(
        IReadOnlyCollection<string> customerKeys,
        DateOnly from,
        DateOnly to,
        CancellationToken ct
    )
    {
        if (Unavailable)
        {
            throw new XdUnavailableException();
        }

        return Task.FromResult<IReadOnlyList<XdBilledDay>>(
            Billed
                // MariaDB's default collation compares customer keys case-insensitively.
                .Where(x =>
                    customerKeys.Contains(x.CustomerKey, StringComparer.OrdinalIgnoreCase)
                    && x.Date >= from
                    && x.Date <= to
                )
                .ToList()
        );
    }
}

public sealed class TestFactory(string connection, Guid clinic, TestXd xd) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Setup:InitializeOnStart", "false");
        builder.UseSetting("Clinic:Id", clinic.ToString());
        builder.UseSetting("ConnectionStrings:Clinic", connection);
        builder.UseSetting("DataProtection:Path", Path.Combine(Path.GetTempPath(), "gabineteflow-test-keys"));
        builder.UseSetting("Communications:RecipientHashKey", "test-only-portal-hmac-key-at-least-32-chars");
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEstablishmentAccessService>();
            services.RemoveAll<IEstablishmentDirectory>();
            services.RemoveAll<IOrganizationModules>();
            services.AddScoped<FixtureEstablishmentAccess>(sp => new FixtureEstablishmentAccess(
                sp.GetRequiredService<ApplicationDbContext>(),
                sp.GetRequiredService<UserManager<AppUser>>(),
                clinic
            ));
            services.AddScoped<IEstablishmentAccessService>(sp =>
                sp.GetRequiredService<FixtureEstablishmentAccess>()
            );
            services.AddScoped<IEstablishmentDirectory>(sp =>
                sp.GetRequiredService<FixtureEstablishmentAccess>()
            );
            services.AddScoped<IOrganizationModules>(sp =>
                sp.GetRequiredService<FixtureEstablishmentAccess>()
            );
            // Dispatch is advanced explicitly by integration tests; background polling would race their assertions.
            services.RemoveAll<IHostedService>();
            services.RemoveAll<IXdIntegrationService>();
            services.AddSingleton<IXdIntegrationService>(xd);
        });
    }
}

public sealed class PostgresFixture : IAsyncLifetime
{
    public Guid ClinicId { get; } = Guid.NewGuid();
    public string Password { get; } = $"Gf!{Guid.NewGuid():N}9a";
    public string Connection { get; private set; } = "";
    public TestFactory Factory { get; private set; } = null!;
    public TestXd Xd { get; } = new();
    private string? admin;
    private string database = "";
    private readonly List<TestFactory> requestHosts = [];

    public async Task InitializeAsync()
    {
        admin = TestPostgres.ConnectionString;
        if (string.IsNullOrWhiteSpace(admin))
        {
            return;
        }

        database = "gabineteflow_test_" + Guid.NewGuid().ToString("N");
        // Migrations run once per test process; every fixture still gets its own copy of the migrated schema.
        var template = await MigratedTemplate.GetAsync(admin);
        await using (var connection = new NpgsqlConnection(admin))
        {
            await connection.OpenAsync();
            // ClearAllPools closes idle template connections asynchronously; PostgreSQL answers 55006
            // while one is still disconnecting. Retry briefly instead of failing the first fixture.
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await using var command = new NpgsqlCommand(
                        $"CREATE DATABASE \"{database}\" TEMPLATE \"{template}\"",
                        connection
                    );
                    await command.ExecuteNonQueryAsync();
                    break;
                }
                catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ObjectInUse && attempt < 5)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(150 * attempt));
                }
            }
        }

        Connection = new NpgsqlConnectionStringBuilder(admin) { Database = database }.ConnectionString;
        Factory = new TestFactory(Connection, ClinicId, Xd);
        var settings = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Setup:Username"] = "admin",
                    ["Setup:Password"] = Password,
                }
            )
            .Build();
        await Api.Setup.BootstrapAsync(Factory.Services, settings, ClinicId);
        settings["Setup:Username"] = "reception";
        settings["Setup:Role"] = "Reception";
        await Api.Setup.BootstrapAsync(Factory.Services, settings, ClinicId);
    }

    public HttpClient Client()
    {
        // Isolate in-memory rate limiter state between scenarios without disabling production security.
        var host = new TestFactory(Connection, ClinicId, Xd);
        requestHosts.Add(host);
        return host.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrWhiteSpace(admin))
        {
            return;
        }

        foreach (var host in requestHosts)
        {
            await host.DisposeAsync();
        }

        await Factory.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        // Only this fixture's generated database, never the database from the supplied connection string.
        if (!database.StartsWith("gabineteflow_test_", StringComparison.Ordinal))
        {
            throw new InvalidOperationException();
        }

        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"DROP DATABASE \"{database}\" WITH (FORCE)", connection);
        await command.ExecuteNonQueryAsync();
    }
}

/// <summary>
/// Database migrated once per test process (application and admin schemas, as in a real deployment) and
/// cloned with CREATE DATABASE ... TEMPLATE by each fixture. Holds no business data: bootstrap stays per fixture.
/// </summary>
internal static class MigratedTemplate
{
    private static readonly object Gate = new();
    private static Task<string>? template;
    private static string? server;
    private static bool dropHooked;

    public static Task<string> GetAsync(string admin)
    {
        lock (Gate)
        {
            if (template is null)
            {
                server = admin;
                template = CreateTrackedAsync(admin);
                if (!dropHooked)
                {
                    dropHooked = true;
                    AppDomain.CurrentDomain.ProcessExit += (_, _) => Drop();
                }
            }

            return template;
        }
    }

    // A cached faulted task would fail every later fixture in the process, so a failed attempt resets
    // the slot and the next caller retries with a fresh template name; the partial template is dropped
    // best-effort. Retrying beats failing fast because template creation is idempotent per attempt.
    private static async Task<string> CreateTrackedAsync(string admin)
    {
        // Unique per attempt: concurrent test processes never clone a template another process is still migrating.
        var name = "gabineteflow_test_template_" + Guid.NewGuid().ToString("N");
        try
        {
            return await CreateAsync(admin, name);
        }
        catch
        {
            lock (Gate)
            {
                template = null;
            }

            try
            {
                await using var connection = new NpgsqlConnection(admin);
                await connection.OpenAsync();
                await using var command = new NpgsqlCommand(
                    $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)",
                    connection
                );
                await command.ExecuteNonQueryAsync();
            }
            catch (NpgsqlException)
            {
                // Best effort; a leaked partial template keeps the disposable gabineteflow_test_ prefix.
            }

            throw;
        }
    }

    private static async Task<string> CreateAsync(string admin, string name)
    {
        await using (var connection = new NpgsqlConnection(admin))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
            await command.ExecuteNonQueryAsync();
        }

        var connectionString = new NpgsqlConnectionStringBuilder(admin) { Database = name }.ConnectionString;
        // The application's own DbContext configuration applies the migrations, exactly as before.
        await using (var factory = new TestFactory(connectionString, Guid.NewGuid(), new TestXd()))
        {
            await using var scope = factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.MigrateAsync();
        }

        await using (
            var adminDb = new GabineteFlow.Admin.Core.Persistence.AdminDbContext(
                new DbContextOptionsBuilder<GabineteFlow.Admin.Core.Persistence.AdminDbContext>()
                    .UseNpgsql(connectionString)
                    .Options
            )
        )
        {
            await adminDb.Database.MigrateAsync();
        }

        // PostgreSQL refuses to copy a template that still has open sessions, including idle pooled ones
        // the application opened under derived connection strings. Fixtures wait for this task, so no other
        // fixture pool exists yet.
        NpgsqlConnection.ClearAllPools();
        return name;
    }

    private static void Drop()
    {
        if (server is null || template is not { IsCompletedSuccessfully: true })
        {
            return;
        }

        try
        {
            using var connection = new NpgsqlConnection(server);
            connection.Open();
            using var command = new NpgsqlCommand(
                $"DROP DATABASE IF EXISTS \"{template.Result}\" WITH (FORCE)",
                connection
            );
            command.ExecuteNonQuery();
        }
        catch (NpgsqlException)
        {
            // Best effort at process exit; the name keeps the gabineteflow_test_ prefix of disposable databases.
        }
    }
}
