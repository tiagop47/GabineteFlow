using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace GabineteFlow.Api.Integration.Tests;

public sealed partial class SigningTests
{
    [PostgresFact]
    public async Task First_direct_publication_is_revision_one()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var body = new
        {
            title = "Consentimento publicado",
            bodyText = "Texto de teste.",
            options = new[]
            {
                new { key = "promotionalEmail", label = "Email promocional" },
                new { key = "promotionalSms", label = "SMS promocional" },
            },
        };

        using var published = await Send(
            leader,
            HttpMethod.Post,
            "/api/documents/templates/rgpd-marketing/versions",
            body
        );
        Assert.Equal(HttpStatusCode.Created, published.StatusCode);
        var revision = await published.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, revision.GetProperty("revision").GetInt32());

        var templates = await leader.GetFromJsonAsync<JsonElement[]>("/api/documents/templates");
        var current = Assert.Single(templates!);
        Assert.Equal(revision.GetProperty("id").GetGuid(), current.GetProperty("id").GetGuid());
        Assert.Equal(body.title, current.GetProperty("title").GetString());
    }
}
