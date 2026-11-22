using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Admin.Api.Controllers;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Tests.Services;

namespace GabineteFlow.Admin.Tests.Http;

public sealed class ResendIntegrationPageTests(AdminApiFixture factory) : IClassFixture<AdminApiFixture>
{
    private const string Path = "/admin/integrations";

    [AdminPostgresFact]
    public async Task Active_resend_badge_tracks_saved_webhook_secret_and_save_errors_receive_focus()
    {
        var organizationId = Guid.NewGuid();
        factory.Repository.Organizations.Add(
            new Organization(organizationId, "Clínica de teste", null, null, DateTimeOffset.UtcNow)
        );
        using var client = factory.CreateHttpsClient();
        using var login = new HttpRequestMessage(HttpMethod.Post, "/admin/api/auth/login")
        {
            Content = JsonContent.Create(
                new AuthController.LoginRequest(AdminApiFixture.TestUsername, AdminApiFixture.TestPassword)
            ),
        };
        login.Headers.Add("X-CSRF-TOKEN", await ReadCsrfAsync(client));
        using var loginResponse = await client.SendAsync(login);
        Assert.Equal(HttpStatusCode.NoContent, loginResponse.StatusCode);
        var csrf = await ReadCsrfAsync(client);
        var fields = new Dictionary<string, string>
        {
            ["ResendOrganizationId"] = organizationId.ToString(),
            ["ResendName"] = "Resend de teste",
            ["ResendApiKey"] = "re_teste123",
            ["ResendFromEmail"] = "no-reply@example.invalid",
        };
        const string warning = "FALTA WEBHOOK SECRET";

        var withoutSecret = await SaveAsync(client, csrf, fields);
        Assert.Contains("CONFIGURADA", withoutSecret);
        Assert.Contains(warning, withoutSecret);
        Assert.Contains("obrigatório para enviar emails", withoutSecret);
        Assert.Contains("Nunca coloque aqui o URL do seu webhook.", withoutSecret);

        fields["ResendIntegrationId"] = Assert
            .Single(factory.Repository.IntegrationConnections)
            .Id.ToString();
        const string secret = "whsec_dGVzdA==";
        fields["ResendWebhookSigningSecret"] = secret;
        fields["ResendBaseUrl"] = "https://example.invalid/api/webhooks/resend";
        var invalid = await SaveAsync(client, csrf, fields);
        Assert.Contains("Não foi possível guardar a conta Resend.", invalid);
        Assert.Contains("role=\"alert\" tabindex=\"-1\" autofocus=\"autofocus\"", invalid);
        Assert.Contains(warning, invalid);
        Assert.DoesNotContain(secret, invalid);

        fields.Remove("ResendBaseUrl");
        fields.Remove("ResendApiKey");
        var withSecret = await SaveAsync(client, csrf, fields);
        Assert.Contains("CONFIGURADA", withSecret);
        Assert.DoesNotContain(warning, withSecret);
        Assert.DoesNotContain(secret, withSecret);
    }

    private static async Task<string?> ReadCsrfAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/admin/api/auth/csrf")).GetProperty("token").GetString();

    private static async Task<string> SaveAsync(
        HttpClient client,
        string? csrf,
        Dictionary<string, string> fields
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Path}?handler=SaveResend")
        {
            Content = new FormUrlEncodedContent(fields),
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }
}
