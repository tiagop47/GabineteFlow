using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Admin.Api.Controllers;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Domain.Entities;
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
