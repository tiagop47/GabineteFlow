using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Communications;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using Xunit.Abstractions;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class QueryExplainFactAttribute : FactAttribute
{
    public const string OutputVariable = "GABINETEFLOW_QUERY_EXPLAIN";

    public QueryExplainFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OutputVariable)))
        {
            Skip = $"Defina {OutputVariable} com a pasta de resultados para medir as consultas.";
        }
    }
}

[Collection(SerialMeasurementCollection.Name)]
public sealed class QueryExplainTests(ITestOutputHelper output)
{
    private const int Warmups = 2;
    private const int Samples = 9;
    private static readonly JsonSerializerOptions ReportFormat = new() { WriteIndented = true };

    [QueryExplainFact]
    public async Task Explain_production_queries_on_synthetic_installation()
    {
        var admin = Environment.GetEnvironmentVariable("GABINETEFLOW_TEST_POSTGRES");
        Assert.False(string.IsNullOrWhiteSpace(admin), "Use a ligação explícita ao contentor descartável.");
        var target = new NpgsqlConnectionStringBuilder(admin);
        Assert.Equal("127.0.0.1", target.Host);
        Assert.Equal(55494, target.Port);
        Assert.Equal("postgres", target.Database);
        Assert.Equal("gabineteflow", target.Username);
        await using (var probe = new NpgsqlConnection(target.ConnectionString))
        {
            await probe.OpenAsync();
            Assert.StartsWith("18.", probe.PostgreSqlVersion.ToString());
            output.WriteLine($"PostgreSQL {probe.PostgreSqlVersion}");
        }

        var directory = Directory.CreateDirectory(
            Environment.GetEnvironmentVariable(QueryExplainFactAttribute.OutputVariable)!
        );
        var fixture = new PostgresFixture();
        try
        {
            await fixture.InitializeAsync();
            var seedClock = Stopwatch.StartNew();
            var (serviceId, practitionerId, counts) = await QueryExplainDataset.SeedAsync(fixture);
            output.WriteLine($"{counts} em {seedClock.Elapsed.TotalSeconds:F0} s");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "dataset.txt"), counts);

            var capture = new Capture();
            var clock = new FixedClock();
            await using var host = fixture.Factory.WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services =>
                {
                    services.ConfigureDbContext<ApplicationDbContext>(options =>
                        options.AddInterceptors(capture)
                    );
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(clock);
                    services.RemoveAll<ISmsGateway>();
                    services.RemoveAll<IEmailGateway>();
                    services.AddSingleton(Mock.Of<ISmsGateway>(MockBehavior.Strict));
                    services.AddSingleton(Mock.Of<IEmailGateway>(MockBehavior.Strict));
                })
            );
            using var staff = host.CreateClient(
                new WebApplicationFactoryClientOptions
                {
                    BaseAddress = new Uri("https://localhost"),
                    AllowAutoRedirect = false,
                }
            );
            using var visitor = host.CreateClient(
                new WebApplicationFactoryClientOptions
                {
                    BaseAddress = new Uri("https://localhost"),
                    AllowAutoRedirect = false,
                }
            );
            await LoginAsync(staff, fixture.Password);

            var day = QueryExplainDataset.Day;

            string Range(DateTimeOffset from, DateTimeOffset to)
            {
                return $"from={from:yyyy-MM-dd'T'HH:mm:ss'Z'}&to={to:yyyy-MM-dd'T'HH:mm:ss'Z'}";
            }

            var slots =
                $"/api/public/booking/{QueryExplainDataset.Slug}/slots?serviceId={serviceId}&date={day.AddDays(1):yyyy-MM-dd}";
            var cases = new (string Name, HttpClient Client, string[] Paths, string Relation)[]
            {
                (
                    "agenda-day",
                    staff,
                    [
                        $"/api/appointments?{Range(day, day.AddDays(1))}",
                        $"/api/equipment/board?date={day:yyyy-MM-dd}",
                    ],
                    "\"Appointments\""
                ),
                (
                    "agenda-week",
                    staff,
                    [$"/api/agenda/team?{Range(day, day.AddDays(7))}"],
                    "\"Appointments\""
                ),
                ("today", staff, ["/api/today"], "\"Appointments\""),
                ("public-slots", visitor, [slots], "\"Appointments\""),
                ("patients", staff, ["/api/patients/page?query=Silva&page=1&pageSize=10"], "\"Patients\""),
                (
                    "cash-day",
                    staff,
                    [$"/api/cash-register/summary?date={day:yyyy-MM-dd}"],
                    "\"CashMovements\""
                ),
                (
                    "activity-month",
                    staff,
                    [$"/api/reports/activity?{Range(day.AddMonths(-1), day)}"],
                    "\"Appointments\""
                ),
            };

            await using var connection = new NpgsqlConnection(fixture.Connection);
            await connection.OpenAsync();
            foreach (var (name, client, paths, relation) in cases)
            {
                async Task RequestAsync()
                {
                    foreach (var path in paths)
                    {
                        await GetAsync(client, path);
                    }
                }

                for (var i = 0; i < Warmups; i++)
                {
                    await RequestAsync();
                }

                var elapsed = new List<double>();
                for (var i = 0; i < Samples; i++)
                {
                    var started = Stopwatch.GetTimestamp();
                    await RequestAsync();
                    elapsed.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                }

                capture.Commands = [];
                await RequestAsync();
                var commands = capture.Commands;
                Assert.Contains(
                    commands,
                    command => command.Sql.Contains(relation, StringComparison.Ordinal)
                );
                capture.Commands = null;
                await WriteReportAsync(directory, name, connection, commands, elapsed);

                if (name == "public-slots")
                {
                    capture.Commands = [];
                    await GetAsync(client, $"{slots}&practitionerId={practitionerId}");
                    Assert.Equal(commands.Count, capture.Commands.Count);
                    capture.Commands = null;
                }
            }

            // Stop the real worker at its first claim, before any dispatch or gateway resolution.
            capture.Commands = [];
            capture.StopAtClaim = true;
            var worker = new OutboxProcessor(
                host.Services.GetRequiredService<IServiceScopeFactory>(),
                new CaptureGate(),
                clock,
                new ConfigurationBuilder().Build(),
                NullLogger<OutboxProcessor>.Instance
            );
            await Assert.ThrowsAsync<ClaimCapturedException>(() => worker.ProcessBatchAsync(default));
            var claim = Assert.Single(capture.Commands);
            capture.Commands = null;
            capture.StopAtClaim = false;
            await WriteReportAsync(directory, "outbox-claim", connection, [claim], [], true);
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    private static async Task LoginAsync(HttpClient client, string password)
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { username = "admin", password }),
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task GetAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        if (!response.IsSuccessStatusCode)
        {
            Assert.Fail(
                $"{path}: HTTP {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}"
            );
        }
    }

    private async Task WriteReportAsync(
        DirectoryInfo directory,
        string name,
        NpgsqlConnection connection,
        IReadOnlyList<Statement> statements,
        IReadOnlyList<double> apiMs,
        bool rollsBack = false
    )
    {
        var results = new List<StatementReport>();
        foreach (var statement in statements)
        {
            var plans = new List<ExplainSample>();
            for (var sample = -Warmups; sample < Samples; sample++)
            {
                await using var transaction = rollsBack ? await connection.BeginTransactionAsync() : null;
                await using var command = new NpgsqlCommand(
                    "EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON) " + statement.Sql,
                    connection,
                    transaction
                );
                foreach (var parameter in statement.Parameters)
                {
                    command.Parameters.Add(parameter.Clone());
                }

                using var json = JsonDocument.Parse((string)(await command.ExecuteScalarAsync())!);
                var plan = json.RootElement[0];
                if (rollsBack)
                {
                    Assert.Equal(1d, plan.GetProperty("Plan").GetProperty("Actual Rows").GetDouble());
                    await transaction!.RollbackAsync();
                }

                if (sample >= 0)
                {
                    plans.Add(
                        new ExplainSample(
                            plan.GetProperty("Execution Time").GetDouble(),
                            plan.GetProperty("Planning Time").GetDouble(),
                            plan.Clone()
                        )
                    );
                }
            }

            var median = plans.OrderBy(x => x.ExecutionMs).ElementAt(Samples / 2);
            results.Add(
                new StatementReport(
                    statement.Sql,
                    statement.Parameters.ToDictionary(
                        x => x.ParameterName,
                        x => x.Value is DBNull ? null : x.Value
                    ),
                    plans.Select(x => x.ExecutionMs).ToArray(),
                    plans.Select(x => x.PlanningMs).ToArray(),
                    median.Plan
                )
            );
        }

        await using var file = File.Create(Path.Combine(directory.FullName, name + ".json"));
        await JsonSerializer.SerializeAsync(file, new { ApiMs = apiMs, Statements = results }, ReportFormat);
        output.WriteLine(
            $"{name}: {statements.Count} comandos, {results.Sum(x => x.ExecutionMs.Order().ElementAt(Samples / 2)):F3} ms de execução SQL (soma das medianas)"
        );
    }

    private sealed record ExplainSample(double ExecutionMs, double PlanningMs, JsonElement Plan);

    private sealed record StatementReport(
        string Sql,
        Dictionary<string, object?> Parameters,
        double[] ExecutionMs,
        double[] PlanningMs,
        JsonElement MedianPlan
    );

    private sealed record Statement(string Sql, NpgsqlParameter[] Parameters);

    private sealed class Capture : DbCommandInterceptor
    {
        public List<Statement>? Commands { get; set; }
        public bool StopAtClaim { get; set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default
        )
        {
            return ValueTask.FromResult(StopAtClaim ? InterceptionResult<int>.SuppressWithResult(0) : result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default
        )
        {
            if (Commands is null)
            {
                return ValueTask.FromResult(result);
            }

            var isSelect = command
                .CommandText.TrimStart()
                .StartsWith("SELECT", StringComparison.OrdinalIgnoreCase);
            // Recovery reads stale claims before the worker reserves a pending message.
            if (StopAtClaim && isSelect)
            {
                return ValueTask.FromResult(result);
            }

            if (isSelect || StopAtClaim)
            {
                Commands.Add(
                    new Statement(
                        command.CommandText,
                        command.Parameters.Cast<NpgsqlParameter>().Select(x => x.Clone()).ToArray()
                    )
                );
            }

            if (StopAtClaim)
            {
                Assert.Contains("FOR UPDATE SKIP LOCKED", command.CommandText);
                Assert.Contains("UPDATE communications.outbox_messages", command.CommandText);
                throw new ClaimCapturedException();
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return QueryExplainDataset.Now;
        }
    }

    private sealed class CaptureGate : IDeliveryGate
    {
        public bool SendingEnabled => true;
    }

    private sealed class ClaimCapturedException : Exception;
}
