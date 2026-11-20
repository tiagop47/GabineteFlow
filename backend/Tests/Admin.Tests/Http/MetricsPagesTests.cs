using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using GabineteFlow.Admin.Api.Controllers;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Tests.Services;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Admin.Tests.Http;

// The metrics and infrastructure pages render only recorded figures: no synthesized series,
// latency/uptime constants or "expected" containers when Docker cannot be reached.
public sealed class MetricsPagesTests(AdminApiFixture factory) : IClassFixture<AdminApiFixture>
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
            Assert.DoesNotContain(invented, global);

        // No backup agent in a fresh database: every page says so.
        Assert.Contains("Requer atenção", global);
        Assert.Contains("O agente de backup na VPS não dá sinal.", global);

        var scoped = await Html(client, $"/admin/metrics?org={org.Id}");
        Assert.Contains("Últimos 30 dias — Métricas", scoped);

        var infrastructure = await Html(client, "/admin/infrastructure");
        foreach (var invented in new[] { "gabineteflow-proxy", "Up (HTTPS/ACME Ativo", "Worker Agendado" })
            Assert.DoesNotContain(invented, infrastructure);
    }

    [Fact]
    public async Task Analytics_page_renders_successfully()
    {
        using var client = await LoginAsync();
        var html = await Html(client, "/admin/analytics");
        Assert.Contains("Análise de Desempenho", html);
        Assert.Contains("Disponibilidade Geral da Plataforma", html);
        Assert.Contains("Flamegraph de Execução da VPS", html);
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
        var nonce = Regex.Match(policy, "'nonce-([^']+)'").Groups[1].Value;
        Assert.NotEmpty(nonce);
        foreach (Match script in Regex.Matches(html, "<script([^>]*)>"))
        {
            var attributes = WebUtility.HtmlDecode(script.Groups[1].Value);
            if (!attributes.Contains("src="))
                Assert.Contains($"nonce=\"{nonce}\"", attributes);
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
}
