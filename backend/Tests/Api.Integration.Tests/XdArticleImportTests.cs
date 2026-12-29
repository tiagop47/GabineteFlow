using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class XdArticleImportTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Import_is_idempotent_preserves_local_choices_and_discontinues_only_missing_imported_articles()
    {
        using var client = await Login("admin");
        using var manualResponse = await Send(
            client,
            HttpMethod.Post,
            "/api/articles",
            new
            {
                name = "Artigo local",
                code = "XD-A",
                price = 9m,
                taxRate = 23m,
                kind = "Product",
            }
        );
        Assert.Equal(HttpStatusCode.Created, manualResponse.StatusCode);
        var manual = (await manualResponse.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id")
            .GetGuid();
        XdCatalogFamily[] families = [new(1, "Serviços", true, null, 3), new(2, "Tratamentos", true, 1, 4)];
        XdCatalogArticle[] articles =
        [
            new("XD-A", "Artigo XD", 12.35m, 23m, ArticleKind.Service, 2, false),
            new("XD-B", "Outro XD", 5m, 0m, ArticleKind.Product, null, false),
        ];

        void Snapshot(IReadOnlyList<XdCatalogArticle> rows, IEnumerable<string> seen, int skipped = 0)
        {
            fixture.Xd.ArticleCatalog = new XdArticleCatalog(
                fixture.Xd.ConnectionId,
                families,
                rows,
                seen.ToHashSet(StringComparer.OrdinalIgnoreCase),
                skipped
            );
        }

        Snapshot(articles, articles.Select(x => x.Key));
        using var first = await Send(client, HttpMethod.Post, "/api/articles/import-xd", new { });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var result = await first.Content.ReadFromJsonAsync<XdArticleImportResult>();
        Assert.Equal(new XdArticleImportResult(2, 0, 2, 0, 0), result);
        var imported = (await client.GetFromJsonAsync<JsonElement[]>("/api/articles"))!.Single(x =>
            x.GetProperty("fromXd").GetBoolean() && x.GetProperty("code").GetString() == "XD-A"
        );
        var id = imported.GetProperty("id").GetGuid();
        var before = await Counts();
        using var repeated = await Send(client, HttpMethod.Post, "/api/articles/import-xd", new { });
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(
            new XdArticleImportResult(0, 0, 0, 0, 0),
            await repeated.Content.ReadFromJsonAsync<XdArticleImportResult>()
        );
        Assert.Equal(before, await Counts());
        using var stopped = await Send(
            client,
            HttpMethod.Put,
            $"/api/articles/{id}/active",
            new { active = false, version = imported.GetProperty("version").GetInt32() }
        );
        Assert.Equal(HttpStatusCode.OK, stopped.StatusCode);
        Snapshot([articles[0] with { Price = 15m }], ["XD-A", "XD-B"], 1);
        using var invalidOther = await Send(client, HttpMethod.Post, "/api/articles/import-xd", new { });
        Assert.Equal(HttpStatusCode.OK, invalidOther.StatusCode);
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var local = await db.Articles.SingleAsync(x => x.Id == manual);
            Assert.Equal(("Artigo local", 9m, true), (local.Name, local.Price, local.Active));
            var xd = await db.Articles.SingleAsync(x => x.Id == id);
            Assert.False(xd.Active);
            Assert.Equal(15m, xd.Price);
            Assert.False((await db.Articles.SingleAsync(x => x.XdItemKey == "XD-B")).DiscontinuedInXd);
            var child = await db.ArticleFamilies.SingleAsync(x => x.XdGroupId == 2);
            Assert.Equal((await db.ArticleFamilies.SingleAsync(x => x.XdGroupId == 1)).Id, child.ParentId);
            Assert.Equal(4, child.SortOrder);
        }

        Snapshot([articles[0] with { Price = 15m }], ["XD-A"]);
        using var missing = await Send(client, HttpMethod.Post, "/api/articles/import-xd", new { });
        Assert.Equal(HttpStatusCode.OK, missing.StatusCode);
        await using var finalScope = fixture.Factory.Services.CreateAsyncScope();
        var final = finalScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.True((await final.Articles.SingleAsync(x => x.XdItemKey == "XD-B")).DiscontinuedInXd);
        Assert.Equal(3, await final.Articles.CountAsync());

        Snapshot([articles[0] with { Price = 15m }, articles[1]], ["XD-A", "XD-B"]);
        using var availableAgain = await Send(client, HttpMethod.Post, "/api/articles/import-xd", new { });
        Assert.Equal(HttpStatusCode.OK, availableAgain.StatusCode);
        final.ChangeTracker.Clear();
        Assert.False((await final.Articles.SingleAsync(x => x.XdItemKey == "XD-B")).DiscontinuedInXd);
        Snapshot([articles[0] with { Price = 15m }], ["XD-A", "XD-B"], 1);
        fixture.Xd.ArticleCatalog = fixture.Xd.ArticleCatalog! with
        {
            DiscontinuedArticleKeys = new HashSet<string> { "XD-B" },
        };
        using var explicitlyStopped = await Send(client, HttpMethod.Post, "/api/articles/import-xd", new { });
        Assert.Equal(HttpStatusCode.OK, explicitlyStopped.StatusCode);
        final.ChangeTracker.Clear();
        Assert.True((await final.Articles.SingleAsync(x => x.XdItemKey == "XD-B")).DiscontinuedInXd);
    }

    [PostgresFact]
    public async Task Reception_cannot_import_and_source_failure_cannot_change_the_local_catalog()
    {
        using var reception = await Login("reception");
        using var denied = await Send(reception, HttpMethod.Post, "/api/articles/import-xd", new { });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var before = await Counts();
        using var admin = await Login("admin");
        fixture.Xd.Unavailable = true;
        try
        {
            using var unavailable = await Send(admin, HttpMethod.Post, "/api/articles/import-xd", new { });
            Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        }
        finally
        {
            fixture.Xd.Unavailable = false;
        }

        Assert.Equal(before, await Counts());
    }

    private async Task<(int Articles, int Families, int Audits)> Counts()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return (
            await db.Articles.CountAsync(),
            await db.ArticleFamilies.CountAsync(),
            await db.AuditEntries.CountAsync()
        );
    }

    private async Task<HttpClient> Login(string username)
    {
        var client = fixture.Client();
        using var response = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username, password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return client;
    }

    private static async Task<HttpResponseMessage> Send(
        HttpClient client,
        HttpMethod method,
        string route,
        object body
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        using var request = new HttpRequestMessage(method, route) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        return await client.SendAsync(request);
    }
}
