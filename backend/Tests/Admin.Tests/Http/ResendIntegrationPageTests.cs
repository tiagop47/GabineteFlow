using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using GabineteFlow.Admin.Api.Controllers;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Tests.Services;

namespace GabineteFlow.Admin.Tests.Http;

public sealed partial class ResendIntegrationPageTests(AdminApiFixture factory)
    : IClassFixture<AdminApiFixture>
{
    private const string Path = "/admin/integrations";
    private const int RegexTimeoutMs = 250;

    [GeneratedRegex("<input [^>]*name=\"DbUser\"[^>]*>", RegexOptions.None, RegexTimeoutMs)]
    private static partial Regex DbUserInput();

    [AdminPostgresFact]
    public async Task Active_resend_badge_tracks_saved_webhook_secret_and_save_errors_receive_focus()
    {
        factory.Repository.Organizations.Clear();
        factory.Repository.IntegrationConnections.Clear();
        var organizationId = Guid.NewGuid();
        factory.Repository.Organizations.Add(
            new Organization(organizationId, "Clínica de teste", null, null, DateTimeOffset.UtcNow)
        );
        using var client = await LoginAsync();
        var csrf = await ReadCsrfAsync(client);
        var fields = new Dictionary<string, string>
        {
            ["ResendName"] = "Resend de teste",
            ["ResendApiKey"] = "re_teste123",
            ["ResendFromEmail"] = "no-reply@example.invalid",
        };
        const string warning = "FALTA WEBHOOK SECRET";

        var withoutSecret = await SaveAsync(client, csrf, fields, "SaveResend");
        Assert.Contains("CONFIGURADA", withoutSecret);
        Assert.Equal(organizationId, Assert.Single(factory.Repository.IntegrationConnections).OrganizationId);
        Assert.DoesNotContain("name=\"ResendOrganizationId\"", withoutSecret);
        Assert.DoesNotContain("Selecione a empresa", withoutSecret);
        Assert.Contains(warning, withoutSecret);
        Assert.Contains("obrigatório para enviar emails", withoutSecret);
        Assert.Contains("Nunca coloque aqui o URL do seu webhook.", withoutSecret);

        fields["ResendIntegrationId"] = Assert
            .Single(factory.Repository.IntegrationConnections)
            .Id.ToString();
        const string secret = "whsec_dGVzdA==";
        fields["ResendWebhookSigningSecret"] = secret;
        fields["ResendBaseUrl"] = "https://example.invalid/api/webhooks/resend";
        var invalid = await SaveAsync(client, csrf, fields, "SaveResend");
        Assert.Contains("Não foi possível guardar a conta Resend.", invalid);
        Assert.Contains("role=\"alert\" tabindex=\"-1\"", invalid);
        Assert.Contains("data-focus-page-error=\"true\"", invalid);
        Assert.Contains("pageError.focus()", invalid);
        Assert.DoesNotContain("autofocus", invalid);
        Assert.Contains(warning, invalid);
        Assert.DoesNotContain(secret, invalid);

        fields.Remove("ResendBaseUrl");
        fields.Remove("ResendApiKey");
        var withSecret = await SaveAsync(client, csrf, fields, "SaveResend");
        Assert.Contains("CONFIGURADA", withSecret);
        Assert.DoesNotContain(warning, withSecret);
        Assert.DoesNotContain(secret, withSecret);
    }

    [AdminPostgresFact]
    public async Task Xd_starts_with_an_empty_user_and_sms_saves_only_for_the_installation_company()
    {
        factory.Repository.Organizations.Clear();
        factory.Repository.IntegrationConnections.Clear();
        using var client = await LoginAsync();
        var csrf = await ReadCsrfAsync(client);
        var page = WebUtility.HtmlDecode(await client.GetStringAsync(Path));
        Assert.Contains("Configure primeiro a empresa desta instalação.", page);
        Assert.DoesNotContain("id=\"config-tabs-container\"", page);

        var fields = new Dictionary<string, string>
        {
            ["USenditName"] = "SMS de teste",
            ["USenditUsername"] = "utilizador-de-teste",
            ["USenditPassword"] = "palavra-passe-ficticia",
            ["USenditSenderName"] = "Teste",
            ["USenditMode"] = "Sandbox",
            ["USenditPricePortugal"] = "1",
            ["USenditPriceInternational"] = "4",
            ["USenditDailyLimitOrg"] = "25",
            ["USenditDailyLimitPlatform"] = "50",
            ["USenditOrganizationId"] = Guid.NewGuid().ToString(),
        };

        var missing = await SaveAsync(client, csrf, fields, "SaveUSendit");
        Assert.Contains("Configure primeiro a empresa desta instalação.", missing);
        Assert.Empty(factory.Repository.IntegrationConnections);

        var company = new Organization(Guid.NewGuid(), "Empresa de teste", null, null, DateTimeOffset.UtcNow);
        factory.Repository.Organizations.Add(company);
        page = WebUtility.HtmlDecode(await client.GetStringAsync(Path));
        var dbUser = DbUserInput().Match(page).Value;
        Assert.Contains("placeholder=\"Ex.: xd_integracao\"", dbUser);
        Assert.Contains("value=\"\"", dbUser);
        Assert.DoesNotContain("name=\"USenditOrganizationId\"", page);
        Assert.DoesNotContain("name=\"OrganizationId\"", page);
        Assert.DoesNotContain("Escolha primeiro a empresa", page);

        var xdFields = new Dictionary<string, string>
        {
            ["OrganizationId"] = Guid.NewGuid().ToString(),
            ["DbUser"] = " ",
        };
        var blankUser = await SaveAsync(client, csrf, xdFields, "Save");
        Assert.Contains("Indique o utilizador da base de dados XD.", blankUser);
        Assert.Empty(factory.Repository.IntegrationConnections);
        xdFields["DbUser"] = "xd_integracao";
        var savedXd = await SaveAsync(client, csrf, xdFields, "Save");
        Assert.Contains("guardada com sucesso", savedXd);
        var xd = Assert.Single(factory.Repository.IntegrationConnections);
        Assert.Equal(IntegrationProvider.Xd, xd.Provider);
        Assert.Equal(company.Id, xd.OrganizationId);

        var saved = await SaveAsync(client, csrf, fields, "SaveUSendit");
        Assert.Contains("guardado com sucesso", saved);
        Assert.Contains("value=\"utilizador-de-teste\"", saved);
        var integration = Assert.Single(
            factory.Repository.IntegrationConnections,
            item => item.Provider == IntegrationProvider.USendit
        );
        Assert.Equal(company.Id, integration.OrganizationId);

        factory.Repository.Organizations.Add(
            new Organization(Guid.NewGuid(), "Segunda empresa de teste", null, null, DateTimeOffset.UtcNow)
        );
        var ambiguous = await SaveAsync(client, csrf, fields, "SaveUSendit");
        Assert.Contains("Esta instalação contém mais de uma empresa.", ambiguous);
        Assert.Contains("Lista indisponível", ambiguous);
        Assert.DoesNotContain("XD Central", ambiguous);
        Assert.DoesNotContain("SMS de teste", ambiguous);
        Assert.DoesNotContain("id=\"config-tabs-container\"", ambiguous);
        Assert.DoesNotContain("handler=Delete", ambiguous);
        Assert.Equal(2, factory.Repository.IntegrationConnections.Count);
    }

    [AdminPostgresFact]
    public async Task Unknown_sms_ids_are_visible_before_confirmation_and_scoped_to_the_company()
    {
        factory.Repository.Organizations.Clear();
        factory.Repository.IntegrationConnections.Clear();
        factory.Repository.OpenUnknownSms.Clear();
        var company = new Organization(Guid.NewGuid(), "Empresa de teste", null, null, DateTimeOffset.UtcNow);
        factory.Repository.Organizations.Add(company);
        Guid[] ids = [Guid.NewGuid(), Guid.NewGuid()];
        var otherId = Guid.NewGuid();
        factory.Repository.OpenUnknownSms[company.Id] = [.. ids];
        factory.Repository.OpenUnknownSms[Guid.NewGuid()] = [otherId];
        using var client = await LoginAsync();

        var page = WebUtility.HtmlDecode(await client.GetStringAsync(Path));

        var confirmation = page.IndexOf("name=\"confirmed\"", StringComparison.Ordinal);
        Assert.True(confirmation > 0);
        foreach (var id in ids)
        {
            var reference = page.IndexOf($"<code>{id}</code>", StringComparison.Ordinal);
            Assert.True(reference >= 0 && reference < confirmation);
        }

        Assert.DoesNotContain(otherId.ToString(), page);
        factory.Repository.OpenUnknownSms.Clear();
    }

    private async Task<HttpClient> LoginAsync()
    {
        var client = factory.CreateHttpsClient();
        using var login = new HttpRequestMessage(HttpMethod.Post, "/admin/api/auth/login")
        {
            Content = JsonContent.Create(
                new AuthController.LoginRequest(AdminApiFixture.TestUsername, AdminApiFixture.TestPassword)
            ),
        };
        login.Headers.Add("X-CSRF-TOKEN", await ReadCsrfAsync(client));
        using var loginResponse = await client.SendAsync(login);
        Assert.Equal(HttpStatusCode.NoContent, loginResponse.StatusCode);
        return client;
    }

    private static async Task<string?> ReadCsrfAsync(HttpClient client)
    {
        return (await client.GetFromJsonAsync<JsonElement>("/admin/api/auth/csrf"))
            .GetProperty("token")
            .GetString();
    }

    private static async Task<string> SaveAsync(
        HttpClient client,
        string? csrf,
        Dictionary<string, string> fields,
        string handler
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Path}?handler={handler}")
        {
            Content = new FormUrlEncodedContent(fields),
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }
}
