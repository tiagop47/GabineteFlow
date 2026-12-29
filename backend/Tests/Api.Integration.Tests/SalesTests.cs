using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using GabineteFlow.Api.Controllers;
using GabineteFlow.Api.Team;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class SalesTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2031, 1, 7, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow()
        {
            return Now;
        }
    }

    [PostgresFact]
    public async Task Refunds_of_previous_day_electronic_sales_close_exactly_with_negative_net_totals()
    {
        var clock = new Clock();
        await using var factory = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(clock))
        );
        using var saleClient = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        using (
            var login = await Send(
                saleClient,
                HttpMethod.Post,
                "/api/auth/login",
                new { username = "admin", password = fixture.Password }
            )
        )
        {
            Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        }

        var article = await Article(saleClient, 20m);
        var card = await SaleId(saleClient, "Card", article);
        var mbWay = await SaleId(saleClient, "MbWay", article);
        clock.Now = clock.Now.AddDays(1);
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        using (
            var login = await Send(
                client,
                HttpMethod.Post,
                "/api/auth/login",
                new { username = "admin", password = fixture.Password }
            )
        )
        {
            Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        }

        using (var refunded = await Void(client, card, "Previous-day card refund"))
        {
            Assert.Equal(HttpStatusCode.OK, refunded.StatusCode);
        }

        using (var refunded = await Void(client, mbWay, "Previous-day MB WAY refund"))
        {
            Assert.Equal(HttpStatusCode.OK, refunded.StatusCode);
        }

        var summary = await Summary(client);
        Assert.Equal(-20m, summary.GetProperty("totalCardIncome").GetDecimal());
        Assert.Equal(-20m, summary.GetProperty("totalMbWayIncome").GetDecimal());
        var day = summary.GetProperty("date").GetString();
        using var closed = await Send(
            client,
            HttpMethod.Post,
            "/api/reports/blind-close",
            new
            {
                date = day,
                countedCash = 0m,
                countedCard = -20m,
                countedMbWay = -20m,
            }
        );
        Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        var saved = await client.GetFromJsonAsync<JsonElement>($"/api/reports/blind-close/{day}");
        Assert.Equal("Exato", saved.GetProperty("status").GetString());
        Assert.Equal(0m, saved.GetProperty("totalDifference").GetDecimal());
        Assert.Equal(-20m, saved.GetProperty("countedCard").GetDecimal());
        Assert.Equal(-20m, saved.GetProperty("countedMbWay").GetDecimal());
    }

    [PostgresFact]
    public async Task A_sale_takes_prices_from_the_catalog_and_enters_the_cash_register()
    {
        using var client = await Login();
        var family = await Created(client, "/api/articles/families", new { name = Unique("Rosto") });
        var cream = await Article(client, 12.50m, family.GetProperty("id").GetGuid());
        var mask = await Article(client, 3m);
        var before = await Summary(client);

        using var sold = await Sell(client, "Card", [(cream, 2), (mask, 1)], Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Created, sold.StatusCode);
        var sale = await sold.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(28m, sale.GetProperty("total").GetDecimal());
        Assert.Equal(2, sale.GetProperty("lines").GetArrayLength());

        var after = await Summary(client);
        Assert.Equal(28m, Delta(before, after, "totalCardIncome"));
        Assert.Equal(0m, Delta(before, after, "expectedCashDrawer"));
    }

    [PostgresFact]
    public async Task The_request_cannot_set_prices_and_bad_values_stop_at_the_json_contract()
    {
        using var client = await Login();
        var article = await Article(client, 10m);

        using var withPrice = await Send(
            client,
            HttpMethod.Post,
            "/api/sales",
            new
            {
                method = "Cash",
                items = new[]
                {
                    new
                    {
                        articleId = article,
                        quantity = 1,
                        unitPrice = 0.01m,
                    },
                },
            },
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.BadRequest, withPrice.StatusCode);

        using var numericMethod = await Send(
            client,
            HttpMethod.Post,
            "/api/sales",
            new { method = 1, items = new[] { new { articleId = article, quantity = 1 } } },
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.BadRequest, numericMethod.StatusCode);

        using var noKey = await Sell(client, "Cash", [(article, 1)], null);
        Assert.Equal(HttpStatusCode.BadRequest, noKey.StatusCode);

        using var badDate = await client.GetAsync("/api/sales?date=ontem");
        Assert.Equal(HttpStatusCode.BadRequest, badDate.StatusCode);
    }

    [PostgresFact]
    public async Task Repeating_a_sale_returns_the_first_one_without_charging_twice()
    {
        using var client = await Login();
        var article = await Article(client, 10m);
        var key = Guid.NewGuid().ToString();
        var before = await Summary(client);

        using var first = await Sell(client, "Cash", [(article, 1)], key);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        using var repeated = await Sell(client, "Cash", [(article, 1)], key);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal("true", repeated.Headers.GetValues("Idempotency-Replayed").Single());
        Assert.Equal(
            (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid(),
            (await repeated.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid()
        );
        Assert.Equal(10m, Delta(before, await Summary(client), "totalCashIncome"));

        using var otherBasket = await Sell(client, "Cash", [(article, 2)], key);
        Assert.Equal(HttpStatusCode.Conflict, otherBasket.StatusCode);
    }

    [PostgresFact]
    public async Task Reading_a_sale_by_its_key_recovers_a_lost_response_without_writing()
    {
        using var client = await Login();
        var article = await Article(client, 10m);
        var key = Guid.NewGuid().ToString();

        using var sold = await Sell(client, "Cash", [(article, 1)], key);
        Assert.Equal(HttpStatusCode.Created, sold.StatusCode);
        var sale = await sold.Content.ReadFromJsonAsync<JsonElement>();
        var charged = await Summary(client);

        using var found = await client.GetAsync($"/api/sales/by-key/{key}");
        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
        Assert.Contains(
            "no-store",
            found.Headers.CacheControl?.ToString(),
            StringComparison.OrdinalIgnoreCase
        );
        var recovered = await found.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(sale.GetProperty("id").GetGuid(), recovered.GetProperty("id").GetGuid());

        using var missing = await client.GetAsync($"/api/sales/by-key/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using var overlong = await client.GetAsync(
            $"/api/sales/by-key/{new string('k', Sale.MaxIdempotencyKeyLength + 1)}"
        );
        Assert.Equal(HttpStatusCode.BadRequest, overlong.StatusCode);

        // Reading by key must never create a movement: only the original sale is counted.
        Assert.Equal(
            charged.GetProperty("totalCashIncome").GetDecimal(),
            (await Summary(client)).GetProperty("totalCashIncome").GetDecimal()
        );
    }

    [PostgresFact]
    public async Task Concurrent_requests_with_one_key_charge_once()
    {
        using var client = await Login();
        var article = await Article(client, 7m);
        var key = Guid.NewGuid().ToString();
        var before = await Summary(client);

        var results = await Task.WhenAll(
            Enumerable.Range(0, 5).Select(_ => Sell(client, "MbWay", [(article, 1)], key))
        );

        Assert.All(results, r => Assert.True(r.IsSuccessStatusCode, r.StatusCode.ToString()));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(7m, Delta(before, await Summary(client), "totalMbWayIncome"));
    }

    [PostgresFact]
    public async Task Voiding_gives_the_money_back_by_method_once_and_needs_a_reason()
    {
        using var client = await Login();
        var article = await Article(client, 20m);
        var before = await Summary(client);
        var cash = await SaleId(client, "Cash", article);
        var card = await SaleId(client, "Card", article);

        using (var noReason = await Void(client, card, " "))
        {
            Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        }

        using (var voided = await Void(client, card, "Engano"))
        {
            Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        }

        using (var again = await Void(client, card, "Outra vez"))
        {
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        }

        (await Void(client, cash, "Engano")).Dispose();

        var after = await Summary(client);
        Assert.Equal(0m, Delta(before, after, "totalCardIncome"));
        Assert.Equal(0m, Delta(before, after, "totalCashIncome"));
        Assert.Equal(0m, Delta(before, after, "expectedCashDrawer"));
        Assert.Equal(0m, Delta(before, after, "totalExpense"));

        var sale = await client.GetFromJsonAsync<JsonElement>($"/api/sales/{card}");
        Assert.Equal("Engano", sale.GetProperty("voidReason").GetString());
    }

    [PostgresFact]
    public async Task Concurrent_voids_give_the_money_back_once()
    {
        using var client = await Login();
        var article = await Article(client, 9m);
        var sale = await SaleId(client, "Cash", article);

        var results = await Task.WhenAll(Void(client, sale, "Um"), Void(client, sale, "Dois"));

        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(2, await db.CashMovements.CountAsync(x => x.SaleId == sale));
    }

    [PostgresFact]
    public async Task Only_cash_sales_raise_the_drawer_and_the_close_matches_the_sales()
    {
        using var client = await Login();
        var article = await Article(client, 15m);
        var before = await Summary(client);

        await SaleId(client, "Cash", article);
        var afterCash = await Summary(client);
        Assert.Equal(15m, Delta(before, afterCash, "expectedCashDrawer"));

        await SaleId(client, "Card", article);
        var afterCard = await Summary(client);
        Assert.Equal(15m, Delta(before, afterCard, "expectedCashDrawer"));
        Assert.Equal(15m, Delta(before, afterCard, "totalCardIncome"));

        var voided = await SaleId(client, "Cash", article);
        (await Void(client, voided, "Engano")).Dispose();
        var summary = await Summary(client);
        Assert.Equal(15m, Delta(before, summary, "expectedCashDrawer"));

        var day = summary.GetProperty("date").GetString();
        using var closed = await Send(
            client,
            HttpMethod.Post,
            "/api/reports/blind-close",
            new
            {
                date = day,
                countedCash = summary.GetProperty("expectedCashDrawer").GetDecimal(),
                countedCard = summary.GetProperty("totalCardIncome").GetDecimal(),
                countedMbWay = summary.GetProperty("totalMbWayIncome").GetDecimal(),
            }
        );
        try
        {
            Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
            Assert.Equal(
                "Exato",
                (await closed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString()
            );
        }
        finally
        {
            using var reopened = await Send(
                client,
                HttpMethod.Post,
                $"/api/reports/blind-close/{day}/reopen",
                new { reason = "Fim do teste" }
            );
            Assert.Equal(HttpStatusCode.NoContent, reopened.StatusCode);
        }
    }

    [PostgresFact]
    public async Task A_closed_day_refuses_sales_and_voids_until_reopened()
    {
        using var client = await Login();
        var article = await Article(client, 5m);
        var earlier = await SaleId(client, "Cash", article);
        var day = (await Summary(client)).GetProperty("date").GetString();

        using (
            var closed = await Send(
                client,
                HttpMethod.Post,
                "/api/reports/blind-close",
                new
                {
                    date = day,
                    countedCash = 0m,
                    countedCard = 0m,
                    countedMbWay = 0m,
                }
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        }

        try
        {
            var key = Guid.NewGuid().ToString();
            using var sale = await Sell(client, "Cash", [(article, 1)], key);
            Assert.Equal(HttpStatusCode.Conflict, sale.StatusCode);
            Assert.Equal(
                "SalesCashDayClosed",
                (await sale.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()
            );
            using var lookup = await client.GetAsync($"/api/sales/by-key/{key}");
            Assert.Equal(HttpStatusCode.NotFound, lookup.StatusCode);
            using (var voided = await Void(client, earlier, "Depois do fecho"))
            {
                Assert.Equal(HttpStatusCode.Conflict, voided.StatusCode);
            }
        }
        finally
        {
            using var reopened = await Send(
                client,
                HttpMethod.Post,
                $"/api/reports/blind-close/{day}/reopen",
                new { reason = "Fim do teste" }
            );
            Assert.Equal(HttpStatusCode.NoContent, reopened.StatusCode);
        }

        await SaleId(client, "Cash", article);
    }

    [PostgresFact]
    public async Task An_article_without_price_or_inactive_cannot_be_sold()
    {
        using var client = await Login();
        var unpriced = await Article(client, 0m);
        using (var sale = await Sell(client, "Cash", [(unpriced, 1)], Guid.NewGuid().ToString()))
        {
            Assert.Equal(HttpStatusCode.Conflict, sale.StatusCode);
        }

        var article = await Article(client, 4m);
        using (
            var off = await Send(
                client,
                HttpMethod.Put,
                $"/api/articles/{article}/active",
                new { active = false, version = 1 }
            )
        )
        {
            Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        }

        using (var sale = await Sell(client, "Cash", [(article, 1)], Guid.NewGuid().ToString()))
        {
            Assert.Equal(HttpStatusCode.Conflict, sale.StatusCode);
        }

        using var unknown = await Sell(client, "Cash", [(Guid.NewGuid(), 1)], Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [PostgresFact]
    public async Task Editing_needs_the_current_version_and_never_rewrites_past_sales()
    {
        using var client = await Login();
        var article = await Article(client, 10m);
        var sale = await SaleId(client, "Cash", article);

        object Body(int version)
        {
            return new
            {
                name = "Novo nome",
                price = 99m,
                taxRate = 6m,
                kind = "Product",
                familyId = (Guid?)null,
                code = (string?)null,
                version,
            };
        }

        using (var stale = await Send(client, HttpMethod.Put, $"/api/articles/{article}", Body(9)))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        }

        using (var saved = await Send(client, HttpMethod.Put, $"/api/articles/{article}", Body(1)))
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        }

        var line = (await client.GetFromJsonAsync<JsonElement>($"/api/sales/{sale}")).GetProperty("lines")[0];
        Assert.Equal(10m, line.GetProperty("unitPrice").GetDecimal());
        Assert.Equal(23m, line.GetProperty("taxRate").GetDecimal());
    }

    [PostgresFact]
    public async Task Reception_sells_but_only_admin_manages_articles_and_voids()
    {
        using var admin = await Login();
        var article = await Article(admin, 6m);
        using var reception = await Login("reception");

        var sale = await SaleId(reception, "Cash", article);
        Assert.NotEmpty(await reception.GetFromJsonAsync<JsonElement[]>("/api/articles") ?? []);

        using (var voided = await Void(reception, sale, "Engano"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, voided.StatusCode);
        }

        using (
            var created = await Send(
                reception,
                HttpMethod.Post,
                "/api/articles",
                new
                {
                    name = "Não",
                    price = 1m,
                    taxRate = 23m,
                    kind = "Product",
                }
            )
        )
        {
            Assert.Equal(HttpStatusCode.Forbidden, created.StatusCode);
        }
    }

    [Theory]
    [InlineData(typeof(SalesController))]
    [InlineData(typeof(ArticlesController))]
    public void Practitioners_stay_blocked_by_the_default_deny_filter(Type controller)
    {
        Assert.DoesNotContain(
            controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly),
            method => method.GetCustomAttributes<EmployeeAccessAttribute>().Any()
        );
    }

    [PostgresFact]
    public async Task A_sale_with_a_patient_shows_in_the_list_and_in_the_gdpr_export()
    {
        using var client = await Login();
        var article = await Article(client, 11m);
        var patient = (
            await Created(client, "/api/patients", new { name = Unique("Paciente"), phone = "913456789" })
        )
            .GetProperty("id")
            .GetGuid();

        using var sold = await Send(
            client,
            HttpMethod.Post,
            "/api/sales",
            new
            {
                method = "Cash",
                patientId = patient,
                items = new[] { new { articleId = article, quantity = 1 } },
            },
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, sold.StatusCode);
        var sale = await sold.Content.ReadFromJsonAsync<JsonElement>();
        var day = (await Summary(client)).GetProperty("date").GetString();

        var listed = await client.GetFromJsonAsync<JsonElement[]>($"/api/sales?date={day}");
        Assert.Contains(listed!, x => x.GetProperty("id").GetGuid() == sale.GetProperty("id").GetGuid());

        using var unknownPatient = await Send(
            client,
            HttpMethod.Post,
            "/api/sales",
            new
            {
                method = "Cash",
                patientId = Guid.NewGuid(),
                items = new[] { new { articleId = article, quantity = 1 } },
            },
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.NotFound, unknownPatient.StatusCode);

        var history = await client.GetFromJsonAsync<JsonElement[]>($"/api/sales/by-patient/{patient}");
        Assert.Equal(sale.GetProperty("id").GetGuid(), Assert.Single(history!).GetProperty("id").GetGuid());
        using (var missing = await client.GetAsync($"/api/sales/by-patient/{Guid.NewGuid()}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        var export = await client.GetFromJsonAsync<JsonElement>($"/api/patients/{patient}/export");
        Assert.Equal(
            sale.GetProperty("id").GetGuid(),
            Assert.Single(export.GetProperty("sales").EnumerateArray()).GetProperty("id").GetGuid()
        );
    }

    // Lisbon is UTC+1 in summer: the history of a summer day used to send a +01:00 bound that Npgsql
    // refuses for timestamptz. Sales minutes away from local midnight must land on their local day.
    [PostgresFact]
    public async Task Sales_near_local_midnight_are_listed_on_their_lisbon_day_in_summer_and_on_dst_days()
    {
        var clock = new Clock { Now = new DateTimeOffset(2031, 7, 14, 20, 0, 0, TimeSpan.Zero) };
        await using var factory = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(clock))
        );
        Guid article;
        using (var client = await LoginAt(factory, clock, clock.Now))
        {
            article = await Article(client, 4m);
        }

        // 00:30 and 23:30 on 15 July (WEST), then 00:10 on 16 July.
        var summerFirst = await SaleAt(
            factory,
            clock,
            new DateTimeOffset(2031, 7, 14, 23, 30, 0, TimeSpan.Zero),
            article
        );
        var summerLast = await SaleAt(
            factory,
            clock,
            new DateTimeOffset(2031, 7, 15, 22, 30, 0, TimeSpan.Zero),
            article
        );
        var summerNext = await SaleAt(
            factory,
            clock,
            new DateTimeOffset(2031, 7, 15, 23, 10, 0, TimeSpan.Zero),
            article
        );
        // Spring forward on 30 March 2031: 23:30 WET on the 29th, 00:30 WET and 23:30 WEST on the 30th.
        var springBefore = await SaleAt(
            factory,
            clock,
            new DateTimeOffset(2031, 3, 29, 23, 30, 0, TimeSpan.Zero),
            article
        );
        var springFirst = await SaleAt(
            factory,
            clock,
            new DateTimeOffset(2031, 3, 30, 0, 30, 0, TimeSpan.Zero),
            article
        );
        var springLast = await SaleAt(
            factory,
            clock,
            new DateTimeOffset(2031, 3, 30, 22, 30, 0, TimeSpan.Zero),
            article
        );

        using var reader = await LoginAt(
            factory,
            clock,
            new DateTimeOffset(2031, 7, 16, 9, 0, 0, TimeSpan.Zero)
        );
        var summer = await SaleIdsOn(reader, "2031-07-15");
        Assert.Contains(summerFirst, summer);
        Assert.Contains(summerLast, summer);
        Assert.DoesNotContain(summerNext, summer);
        Assert.Contains(summerNext, await SaleIdsOn(reader, "2031-07-16"));
        var spring = await SaleIdsOn(reader, "2031-03-30");
        Assert.Contains(springFirst, spring);
        Assert.Contains(springLast, spring);
        Assert.DoesNotContain(springBefore, spring);
        Assert.Contains(springBefore, await SaleIdsOn(reader, "2031-03-29"));
    }

    private static async Task<HashSet<Guid>> SaleIdsOn(HttpClient client, string day)
    {
        using var response = await client.GetAsync($"/api/sales?date={day}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var sales = await response.Content.ReadFromJsonAsync<JsonElement[]>();
        return sales!.Select(x => x.GetProperty("id").GetGuid()).ToHashSet();
    }

    // Sessions last 8 hours on the test clock, so each instant gets its own login.
    private async Task<Guid> SaleAt(
        WebApplicationFactory<Program> factory,
        Clock clock,
        DateTimeOffset at,
        Guid article
    )
    {
        using var client = await LoginAt(factory, clock, at);
        return await SaleId(client, "Card", article);
    }

    private async Task<HttpClient> LoginAt(
        WebApplicationFactory<Program> factory,
        Clock clock,
        DateTimeOffset at
    )
    {
        clock.Now = at;
        var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        using var login = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = "admin", password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        return client;
    }

    private static string Unique(string name)
    {
        return $"{name} {Guid.NewGuid():N}"[..20];
    }

    private static decimal Delta(JsonElement before, JsonElement after, string field)
    {
        return after.GetProperty(field).GetDecimal() - before.GetProperty(field).GetDecimal();
    }

    private static Task<JsonElement> Summary(HttpClient client)
    {
        return client.GetFromJsonAsync<JsonElement>("/api/cash-register/summary");
    }

    private static async Task<Guid> Article(HttpClient client, decimal price, Guid? family = null)
    {
        return (
            await Created(
                client,
                "/api/articles",
                new
                {
                    name = Unique("Artigo"),
                    price,
                    taxRate = 23m,
                    kind = "Product",
                    familyId = family,
                }
            )
        ).GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> Created(HttpClient client, string url, object body)
    {
        using var response = await Send(client, HttpMethod.Post, url, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<Guid> SaleId(HttpClient client, string method, Guid article)
    {
        using var sold = await Sell(client, method, [(article, 1)], Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Created, sold.StatusCode);
        return (await sold.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> Sell(
        HttpClient client,
        string method,
        (Guid Article, int Quantity)[] items,
        string? key
    )
    {
        return Send(
            client,
            HttpMethod.Post,
            "/api/sales",
            new { method, items = items.Select(x => new { articleId = x.Article, quantity = x.Quantity }) },
            key
        );
    }

    private static Task<HttpResponseMessage> Void(HttpClient client, Guid sale, string reason)
    {
        return Send(client, HttpMethod.Post, $"/api/sales/{sale}/void", new { reason });
    }

    private async Task<HttpClient> Login(string user = "admin")
    {
        var client = fixture.Client();
        using var login = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = user, password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        return client;
    }

    private static async Task<HttpResponseMessage> Send(
        HttpClient client,
        HttpMethod method,
        string url,
        object body,
        string? key = null
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        return await client.SendAsync(request);
    }
}
