using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using GabineteFlow.Admin.Api.Controllers;
using GabineteFlow.Admin.Domain.Entities;

namespace GabineteFlow.Admin.Tests.Http;

public sealed partial class AdminAccessibilityTests(AdminApiFixture factory) : IClassFixture<AdminApiFixture>
{
    [GeneratedRegex("role=\"tab\"")]
    private static partial Regex RoleTab();

    [GeneratedRegex("role=\"tabpanel\"")]
    private static partial Regex RoleTabPanel();

    [GeneratedRegex("<div id=\"tab-content-usendit\"[^>]*>")]
    private static partial Regex TabContentUsendit();

    [GeneratedRegex("<div id=\"tab-content-xd\"[^>]*>")]
    private static partial Regex TabContentXd();

    [Fact]
    public async Task Admin_layout_exposes_a_skip_link_and_high_contrast_focus()
    {
        using var client = await LoginAsync();

        var html = await Html(client, "/admin/metrics");
        Assert.Contains("Saltar para o conteúdo", html);
        Assert.Contains("id=\"main-content\"", html);

        using var css = await client.GetAsync("/css/admin.css");
        Assert.Equal(HttpStatusCode.OK, css.StatusCode);
        var styles = await css.Content.ReadAsStringAsync();
        Assert.Contains(":focus-visible", styles);
        Assert.Contains("outline:2px solid #09090b", styles);
        // Zinc 400/500 text does not reach WCAG AA on zinc-50/zinc-100 surfaces.
        Assert.DoesNotContain(".text-zinc-400", styles);
        Assert.DoesNotContain(".text-zinc-500", styles);
    }

    [Fact]
    public async Task Integrations_tablist_exposes_state_and_every_field_has_a_label()
    {
        EnsureCompany();
        using var client = await LoginAsync();

        var html = await Html(client, "/admin/integrations?tab=xd");
        Assert.Contains("role=\"tablist\"", html);
        Assert.Contains("role=\"tab\"", html);
        Assert.Contains("aria-selected=\"true\"", html);
        Assert.Contains("aria-controls=\"tab-content-xd\"", html);
        Assert.Equal(3, RoleTab().Count(html));
        Assert.Equal(3, RoleTabPanel().Count(html));
        Assert.Contains("aria-labelledby=\"tab-btn-xd\"", html);

        var inactive = TabContentUsendit().Match(html).Value;
        Assert.Contains(" hidden", inactive);
        var active = TabContentXd().Match(html).Value;
        Assert.DoesNotContain(" hidden", active);

        foreach (var label in new[] { "Name", "Host", "Port", "Database", "DbUser", "Password" })
        {
            Assert.Contains($"for=\"{label}\"", html);
        }

        foreach (
            var label in new[]
            {
                "USenditName",
                "USenditUsername",
                "USenditMode",
                "USenditSenderName",
                "USenditPricePortugal",
                "USenditPriceInternational",
                "USenditDailyLimitOrg",
                "USenditDailyLimitPlatform",
                "ResendName",
                "ResendFromEmail",
                "ResendFromName",
                "ResendReplyTo",
            }
        )
        {
            Assert.Contains($"for=\"{label}\"", html);
        }

        Assert.Contains("for=\"usendit-password-input\"", html);
        Assert.Contains("for=\"resend-apikey-input\"", html);
        Assert.Contains("for=\"resend-whsec-input\"", html);

        // Enter submits the primary action because Save comes before Test in the form.
        Assert.True(Index(html, "GUARDAR E ATIVAR LIGAÇÃO XD") < Index(html, "TESTAR CONEXÃO AO XD"));
        Assert.True(
            Index(html, "GUARDAR GATEWAY USENDIT") < Index(html, "VALIDAR CREDENCIAIS E CONSULTAR SALDO")
        );
        Assert.DoesNotContain("text-zinc-400", html);
        Assert.DoesNotContain("text-zinc-500", html);
    }

    [Fact]
    public async Task Errors_filter_and_resolution_note_are_labelled()
    {
        using var client = await LoginAsync();

        var html = await Html(client, "/admin/errors");
        Assert.Contains("for=\"errors-search\"", html);
        Assert.Contains("id=\"errors-search\"", html);
        Assert.Contains("for=\"errors-status\"", html);
        Assert.Contains("id=\"errors-status\"", html);
        Assert.DoesNotContain("text-zinc-400", html);
        Assert.DoesNotContain("text-zinc-500", html);
    }

    [Fact]
    public async Task Commands_keys_and_endpoints_offer_a_copy_button()
    {
        EnsureCompany();
        using var client = await LoginAsync();

        var backups = await Html(client, "/admin/backups");
        Assert.Contains(
            "data-copy=\"sudo docker compose -p gabineteflow-vps logs --tail 50 backup\"",
            backups
        );

        var infrastructure = await Html(client, "/admin/infrastructure");
        Assert.Contains("data-copy=\"docker compose ps\"", infrastructure);
        Assert.Matches("data-copy='[^']*Painel-Admin-VPS\\.ps1[^']*'", infrastructure);

        var integrations = await Html(client, "/admin/integrations?tab=usendit");
        Assert.Contains("data-copy=\"https://apitest.usendit.pt/v2/remoteusendit.asmx\"", integrations);
        Assert.Contains("aria-label=\"Copiar endpoint oficial uSendit\"", integrations);
    }

    [Fact]
    public async Task Served_javascript_disables_duplicate_submits_and_adds_copy()
    {
        using var client = await LoginAsync();

        using var response = await client.GetAsync("/js/admin.js");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var script = await response.Content.ReadAsStringAsync();
        Assert.Contains("navigator.clipboard", script);
        Assert.Contains("data-copy", script);
        Assert.Contains("form[aria-busy=\"true\"]", script);
        Assert.Contains("disabledBySubmit", script);
        Assert.Contains("ArrowRight", script);
    }

    private void EnsureCompany()
    {
        // One installation company: tests in this class share the fixture.
        factory.Repository.Organizations.Clear();
        factory.Repository.Organizations.Add(
            new Organization(Guid.NewGuid(), "Clínica de teste", "Teste", null, DateTimeOffset.UtcNow)
        );
    }

    private static int Index(string html, string value)
    {
        return html.IndexOf(value, StringComparison.Ordinal);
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
