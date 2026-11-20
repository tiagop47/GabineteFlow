using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Admin.Core.Hosting;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class MvcValidationWarmupTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public void Startup_prepares_the_request_models_including_nested_records()
    {
        // Running it again counts what startup covers: every action parameter and what they contain.
        var prepared = MvcValidationWarmup.Run(fixture.Factory.Services);

        Assert.True(prepared > 50, $"Só {prepared} modelos preparados.");
    }

    [PostgresFact]
    public async Task Validation_still_rejects_bad_requests_after_the_preparation()
    {
        var client = fixture.Client();
        await SendAsync(client, "/api/auth/login", new { username = "admin", password = fixture.Password });

        // A required record parameter is missing: the prepared validation must still catch it.
        using var response = await SendAsync(
            client,
            "/api/articles",
            new
            {
                price = 1m,
                taxRate = 23m,
                kind = "Product",
            }
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string url, object body)
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        return await client.SendAsync(request);
    }
}
