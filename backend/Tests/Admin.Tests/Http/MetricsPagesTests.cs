using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using GabineteFlow.Admin.Api.Controllers;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Tests.Fakes;
using GabineteFlow.Admin.Tests.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using AnalyticsPage = GabineteFlow.Admin.Api.Pages.Analytics.IndexModel;
using Match = System.Text.RegularExpressions.Match;

namespace GabineteFlow.Admin.Tests.Http;

// The metrics and infrastructure pages render only recorded figures: no synthesized series,
// latency/uptime constants or "expected" containers when Docker cannot be reached.
public sealed partial class MetricsPagesTests(AdminApiFixture factory) : IClassFixture<AdminApiFixture>
{
    [Fact]
    public async Task Metrics_and_infrastructure_show_real_figures_only()
    {
        var org = new Organization(
            Guid.NewGuid(),
            "Clínica Métricas Lda",
            "Métricas",
            null,
            DateTimeOffset.UtcNow
        );
        // The fixture is shared by the class; one company per installation.
        factory.Repository.Organizations.Clear();
        factory.Repository.Organizations.Add(org);
        factory.Repository.Activity[org.Id] = new OrganizationActivityView(
            37,
            4,
            6,
            12,
            81,
            DateTimeOffset.UtcNow
        );
        using var client = await LoginAsync();

        var global = await Html(client, "/admin/metrics");
        Assert.Contains("Métricas", global);
        Assert.Contains(">37<", global.Replace(" ", ""));

        foreach (var invented in new[] { "99.98", "32.4 ms", "28 ms", "19 ms", "P95", "REGRESSÃO" })
        {
            Assert.DoesNotContain(invented, global);
        }

        // No backup agent in a fresh database: every page says so.
        Assert.Contains("Requer atenção", global);
        Assert.Contains("O agente de backup na VPS não dá sinal.", global);

        var scoped = await Html(client, $"/admin/metrics?org={org.Id}");
        Assert.Contains("Últimos 30 dias — Métricas", scoped);

        var infrastructure = await Html(client, "/admin/infrastructure");
        foreach (var invented in new[] { "gabineteflow-proxy", "Up (HTTPS/ACME Ativo", "Worker Agendado" })
        {
            Assert.DoesNotContain(invented, infrastructure);
        }
    }

    [AdminPostgresFact]
    public async Task Analytics_omits_availability_and_synthetic_profiling_without_telemetry()
    {
        using var client = await LoginAsync();
        factory.Repository.DailyTelemetry = [];
        try
        {
            var html = await Html(client, "/admin/analytics");
            Assert.Contains("Análise de desempenho", html);
            Assert.DoesNotContain("Observabilidade VPS", html);
            Assert.DoesNotContain("Disponibilidade geral da plataforma", html);
            Assert.DoesNotContain("platform-availability", html);
            Assert.Matches(@"Variação semanal de ações</dt>\s*<dd[^>]*>Sem dados</dd>", html);
            Assert.DoesNotMatch(@"100(?:[.,]0+)?\s*%", html);
            Assert.DoesNotContain("operacionais", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("flamegraph", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Row-Level Security", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("chartForecast", html);
        }
        finally
        {
            factory.Repository.DailyTelemetry = null;
        }
    }

    [AdminPostgresFact]
    public async Task Analytics_keeps_the_recorded_audit_and_outbox_counts()
    {
        using var client = await LoginAsync();
        var html = await Html(client, "/admin/analytics?periodDays=7");
        Assert.Contains("Ações de auditoria (7 dias)", html);
        Assert.Contains(">28</dd>", html);
        Assert.Contains("\"outbox\":[10,10,10,10,10,10,10]", html);
        Assert.Contains("Escolha um período de 14 dias ou mais para comparar", html);
        Assert.Contains("projeção estimada", html);
        Assert.DoesNotContain("stacked: true", html);
    }

    [AdminPostgresFact]
    public async Task Analytics_distinguishes_a_zero_previous_week_from_missing_telemetry()
    {
        using var client = await LoginAsync();
        factory.Repository.DailyTelemetry = AnalyticsPageModelTests.DailyPoints(0);
        try
        {
            var html = await Html(client, "/admin/analytics?periodDays=14");
            Assert.Contains("Sem ações na semana anterior", html);
        }
        finally
        {
            factory.Repository.DailyTelemetry = null;
        }
    }

    [Fact]
    public async Task Administrative_pages_use_local_css_and_nonce_bound_scripts()
    {
        using var client = await LoginAsync();
        using var response = await client.GetAsync("/admin/analytics");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        var policy = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.DoesNotContain("cdn.tailwindcss.com", html);
        Assert.DoesNotContain("script-src 'self' 'unsafe-inline'", policy);
        Assert.Contains("script-src-attr 'none'", policy);
        Assert.Contains("/css/admin.css", html);
        var nonce = NonceRegex().Match(policy).Groups[1].Value;
        Assert.NotEmpty(nonce);
        foreach (Match script in ScriptTagRegex().Matches(html))
        {
            var attributes = WebUtility.HtmlDecode(script.Groups[1].Value);
            if (!attributes.Contains("src="))
            {
                Assert.Contains($"nonce=\"{nonce}\"", attributes);
            }
        }

        Assert.DoesNotMatch(@"(?i)\son(?:click|change|submit|input)=", html);
        using var second = await client.GetAsync("/admin/analytics");
        Assert.DoesNotContain(
            $"'nonce-{nonce}'",
            second.Headers.GetValues("Content-Security-Policy").Single()
        );
        using var css = await client.GetAsync("/css/admin.css");
        Assert.Equal(HttpStatusCode.OK, css.StatusCode);
        Assert.Contains(".flex", await css.Content.ReadAsStringAsync());
    }

    [AdminPostgresFact]
    public async Task Admin_pages_show_unlimited_users()
    {
        // The fixture is shared by the class; start with an empty installation so /admin/organizations/new renders.
        factory.Repository.Organizations.Clear();
        using var client = await LoginAsync();
        var newOrgHtml = await Html(client, "/admin/organizations/new");
        Assert.Contains("Ilimitado", newOrgHtml);
        Assert.DoesNotContain("Ilimitados", newOrgHtml);
        Assert.DoesNotContain("MAX:", newOrgHtml);
        Assert.DoesNotContain("MaxActiveUsers", newOrgHtml);

        var now = DateTimeOffset.UtcNow;
        var org = new Organization(Guid.NewGuid(), "Clínica de teste", null, null, now);
        factory.Repository.Organizations.Add(org);
        factory.Repository.Subscriptions.Add(
            new Subscription(Guid.NewGuid(), org.Id, SubscriptionStatus.Active, now, now.AddDays(30), 1)
        );

        foreach (var path in new[] { "/admin/organizations", "/admin/subscriptions" })
        {
            var html = await Html(client, path);
            Assert.Contains("Ilimitado", html);
            Assert.DoesNotContain("Ilimitados", html);
            Assert.DoesNotContain("MAX:", html);
            Assert.DoesNotContain("MaxActiveUsers", html);
        }
    }

    private static async Task<string> Html(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"{url}: {(int)response.StatusCode} {body[..Math.Min(body.Length, 2000)]}"
        );
        return WebUtility.HtmlDecode(body);
    }

    private async Task<HttpClient> LoginAsync()
    {
        var client = factory.CreateHttpsClient();
        var csrf = await client.GetFromJsonAsync<JsonElement>("/admin/api/auth/csrf");
        var login = new HttpRequestMessage(HttpMethod.Post, "/admin/api/auth/login")
        {
            Content = JsonContent.Create(
                new AuthController.LoginRequest(AdminApiFixture.TestUsername, AdminApiFixture.TestPassword)
            ),
        };
        login.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        using var response = await client.SendAsync(login);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return client;
    }

    [GeneratedRegex("'nonce-([^']+)'")]
    private static partial Regex NonceRegex();

    [GeneratedRegex("<script([^>]*)>")]
    private static partial Regex ScriptTagRegex();
}

public sealed class AnalyticsPageModelTests
{
    [Theory]
    [InlineData(0, null)]
    [InlineData(2, 100.0)]
    public async Task Analytics_keeps_daily_counts_and_calculates_change_only_with_a_baseline(
        int previousWeek,
        double? expectedChange
    )
    {
        var repository = new InMemoryAdminRepository { DailyTelemetry = DailyPoints(previousWeek) };
        var errors = new Mock<IPlatformErrorService>();
        errors
            .Setup(service => service.GetSummaryAsync(default))
            .ReturnsAsync(new PlatformErrorSummaryDto(3, 3, 2, null));
        var page = new AnalyticsPage(
            new AdminApplicationService(repository, TimeProvider.System),
            new AdminReadService(repository),
            errors.Object,
            NullLogger<AnalyticsPage>.Instance
        )
        {
            PeriodDays = 14,
        };

        await page.OnGetAsync(default);

        Assert.Equal(14, page.Series.Count);
        Assert.Equal(7 * (previousWeek + 4), page.Summary?.TotalActions);
        Assert.Equal(expectedChange, page.Summary?.WeekOverWeekChange);
        Assert.Equal(2, page.ErrorsLast24Hours);
    }

    [Fact]
    public async Task Analytics_logs_unavailable_error_summary_without_the_exception_or_its_text()
    {
        var repository = new InMemoryAdminRepository { DailyTelemetry = [] };
        var errors = new Mock<IPlatformErrorService>();
        errors
            .Setup(service => service.GetSummaryAsync(default))
            .ThrowsAsync(
                new InvalidOperationException(
                    "Dados fictícios: teste@example.invalid",
                    new TimeoutException("Contacto fictício: +351912345678")
                )
            );
        var logger = new Mock<ILogger<AnalyticsPage>>();
        var page = new AnalyticsPage(
            new AdminApplicationService(repository, TimeProvider.System),
            new AdminReadService(repository),
            errors.Object,
            logger.Object
        );

        await page.OnGetAsync(default);

        Assert.Null(page.ErrorsLast24Hours);
        Assert.Null(page.Summary);
        logger.Verify(
            log =>
                log.Log(
                    LogLevel.Warning,
                    It.IsAny<EventId>(),
                    It.Is<It.IsAnyType>((state, _) => HasSafeErrorType(state)),
                    null,
                    It.IsAny<Func<It.IsAnyType, Exception?, string>>()
                ),
            Times.Once
        );
    }

    private static bool HasSafeErrorType(object state)
    {
        return state is IReadOnlyList<KeyValuePair<string, object?>> fields
            && fields.Any(field =>
                field.Key == "ExceptionType" && Equals(field.Value, "InvalidOperationException")
            )
            && state.ToString()
                == "Platform error summary unavailable. ExceptionType=InvalidOperationException";
    }

    internal static IReadOnlyList<DailyMetricPointView> DailyPoints(int previousWeek)
    {
        return Enumerable
            .Range(0, 14)
            .Select(day => new DailyMetricPointView(
                new DateOnly(2026, 11, 1).AddDays(day),
                5,
                2,
                1,
                10,
                day < 7 ? previousWeek : 4
            ))
            .ToList();
    }
}
