using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Admin.Api.Controllers;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Tests.Services;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Admin.Tests.Http;

public sealed class SupportContactPageTests(AdminApiFixture factory) : IClassFixture<AdminApiFixture>
{
    private const string Path = "/admin/organizations/support";

    [AdminPostgresFact]
    public async Task Admin_validates_normalizes_and_clears_the_installation_support_contact()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var application = scope.ServiceProvider.GetRequiredService<AdminApplicationService>();
        await application.CreateOrganizationAsync(
            "test-owner",
            new CreateOrganizationRequest("Empresa de teste", null, null, null, null),
            default
        );

        using var client = factory.CreateHttpsClient();
        using var login = new HttpRequestMessage(HttpMethod.Post, "/admin/api/auth/login")
        {
            Content = JsonContent.Create(
                new AuthController.LoginRequest(AdminApiFixture.TestUsername, AdminApiFixture.TestPassword)
            ),
        };
        login.Headers.Add("X-CSRF-TOKEN", await Csrf(client));
        using var authenticated = await client.SendAsync(login);
        Assert.Equal(HttpStatusCode.NoContent, authenticated.StatusCode);

        using var page = await client.GetAsync(Path);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);

        const string name = "Suporte GabineteFlow";
        const string phone = "(21) 000 00 00";
        const string whatsapp = "00351 910 000 000";
        const string email = "suporte@example.test";
        const string schedule = "Dias uteis, 9h-19h";
        var token = await Csrf(client);
        foreach (
            var (displayName, telephone, whatsAppNumber, address, hours) in new[]
            {
                ("<b>Suporte</b>", phone, whatsapp, email, schedule),
                (new string('a', 81), phone, whatsapp, email, schedule),
                ("", phone, whatsapp, email, schedule),
                (name, "911", whatsapp, email, schedule),
                (name, phone, "+,351910000000", email, schedule),
                (name, phone, whatsapp, "Suporte <suporte@example.test>", schedule),
                (name, phone, whatsapp, new string('a', 255) + "@example.test", schedule),
                (name, phone, whatsapp, email, "<b>Dias uteis</b>"),
                (name, phone, whatsapp, email, new string('a', 121)),
                (name, "", "", "", schedule),
            }
        )
        {
            using var invalid = await Post(
                client,
                token,
                1,
                displayName,
                telephone,
                whatsAppNumber,
                address,
                hours
            );
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }

        using var saved = await Post(
            client,
            token,
            1,
            $" {name} ",
            phone,
            whatsapp,
            $" {email} ",
            $" {schedule} "
        );
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var html = await saved.Content.ReadAsStringAsync();
        foreach (var value in new[] { name, "+351210000000", "+351910000000", email, schedule })
        {
            Assert.Contains($"value=\"{value}\"", WebUtility.HtmlDecode(html));
        }

        using var stale = await Post(client, token, 1, name, phone, whatsapp, email, schedule);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        using var cleared = await Post(client, token, 2, "", "", "", "", "");
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.DoesNotContain(email, await cleared.Content.ReadAsStringAsync());

        var audit = factory
            .Repository.CommercialAuditEntries.Where(x => x.Action == "Organization.SupportContactUpdated")
            .ToArray();
        Assert.Equal(2, audit.Length);
        Assert.All(audit, entry => Assert.DoesNotContain(email, entry.Details ?? ""));
    }

    private static async Task<string> Csrf(HttpClient client)
    {
        return (await client.GetFromJsonAsync<JsonElement>("/admin/api/auth/csrf"))
            .GetProperty("token")
            .GetString()!;
    }

    private static async Task<HttpResponseMessage> Post(
        HttpClient client,
        string token,
        int version,
        string name,
        string phone,
        string whatsapp,
        string email,
        string schedule
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Path)
        {
            Content = new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["Version"] = version.ToString(),
                    ["DisplayName"] = name,
                    ["Phone"] = phone,
                    ["WhatsApp"] = whatsapp,
                    ["Email"] = email,
                    ["Schedule"] = schedule,
                }
            ),
        };
        request.Headers.Add("X-CSRF-TOKEN", token);
        return await client.SendAsync(request);
    }
}
