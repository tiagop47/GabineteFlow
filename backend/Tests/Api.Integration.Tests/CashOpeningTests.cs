using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using GabineteFlow.Api.Controllers;
using GabineteFlow.Api.Team;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

// One opening per day and fixture, so each class holds one day's story.
public sealed class CashOpeningTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task The_last_counted_cash_is_suggested_and_the_drawer_starts_with_what_was_confirmed()
    {
        using var client = await CashTestClient.Login(fixture);

        var empty = await CashTestClient.Status(client);
        Assert.False(empty.GetProperty("opened").GetBoolean());
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("suggestedAmount").ValueKind);

        using (var older = await CashTestClient.Close(client, "2020-01-10", 10m))
        {
            Assert.Equal(HttpStatusCode.OK, older.StatusCode);
        }

        using (var latest = await CashTestClient.Close(client, "2020-01-11", 50m))
        {
            Assert.Equal(HttpStatusCode.OK, latest.StatusCode);
        }

        using (var reopened = await CashTestClient.Close(client, "2020-01-12", 999m))
        {
            Assert.Equal(HttpStatusCode.OK, reopened.StatusCode);
        }

        using (
            var undone = await CashTestClient.Send(
                client,
                "/api/reports/blind-close/2020-01-12/reopen",
                new { reason = "Contagem errada" }
            )
        )
        {
            Assert.Equal(HttpStatusCode.NoContent, undone.StatusCode);
        }

        var before = await CashTestClient.Status(client);
        Assert.Equal(50m, before.GetProperty("suggestedAmount").GetDecimal());
        Assert.Equal("2020-01-11", before.GetProperty("lastCloseDate").GetString());
        var drawer = await CashTestClient.Drawer(client);

        using (
            var forged = await CashTestClient.Send(
                client,
                CashTestClient.Url,
                new
                {
                    amount = 1m,
                    date = before.GetProperty("date").GetString(),
                    suggestedAmount = 1m,
                }
            )
        )
        {
            Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        }

        using (var negative = await CashTestClient.Open(client, -1m))
        {
            Assert.Equal(HttpStatusCode.BadRequest, negative.StatusCode);
        }

        using var opened = await CashTestClient.Open(client, 45m);
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        var after = await opened.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(after.GetProperty("opened").GetBoolean());
        Assert.Equal(45m, after.GetProperty("openedAmount").GetDecimal());
        Assert.Equal(50m, after.GetProperty("suggestedAmount").GetDecimal());
        Assert.Equal(-5m, after.GetProperty("difference").GetDecimal());
        Assert.Equal(drawer + 45m, await CashTestClient.Drawer(client));

        using var again = await CashTestClient.Open(client, 45m);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(drawer + 45m, await CashTestClient.Drawer(client));
    }

    [Fact]
    public void Practitioners_stay_blocked_by_the_default_deny_filter()
    {
        Assert.DoesNotContain(
            typeof(CashOpeningController).GetMethods(
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly
            ),
            method => method.GetCustomAttributes<EmployeeAccessAttribute>().Any()
        );
    }
}

public sealed class CashOpeningConcurrencyTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Concurrent_openings_count_the_float_once()
    {
        using var client = await CashTestClient.Login(fixture);
        var drawer = await CashTestClient.Drawer(client);

        var results = await Task.WhenAll(
            Enumerable.Range(0, 4).Select(_ => CashTestClient.Open(client, 30m))
        );

        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Equal(3, results.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(drawer + 30m, await CashTestClient.Drawer(client));
    }
}

public sealed class CashOpeningWithEmptyDrawerTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task An_empty_drawer_can_be_opened_and_stops_being_asked()
    {
        using var client = await CashTestClient.Login(fixture);
        var drawer = await CashTestClient.Drawer(client);

        using var opened = await CashTestClient.Open(client, 0m);

        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        Assert.True((await CashTestClient.Status(client)).GetProperty("opened").GetBoolean());
        Assert.Equal(drawer, await CashTestClient.Drawer(client));
    }
}

public sealed class CashOpeningAfterManualFloatTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task A_float_registered_by_hand_is_not_counted_twice()
    {
        using var client = await CashTestClient.Login(fixture);
        using (
            var manual = await CashTestClient.Send(
                client,
                "/api/cash-register/movements",
                new
                {
                    type = "Float",
                    method = "Cash",
                    amount = 20m,
                    description = "Fundo",
                }
            )
        )
        {
            Assert.Equal(HttpStatusCode.Created, manual.StatusCode);
        }

        Assert.True((await CashTestClient.Status(client)).GetProperty("opened").GetBoolean());
        using var opened = await CashTestClient.Open(client, 20m);
        Assert.Equal(HttpStatusCode.Conflict, opened.StatusCode);
    }
}

public sealed class CashOpeningOnClosedDayTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task A_closed_day_cannot_be_opened()
    {
        using var client = await CashTestClient.Login(fixture);
        var today = (await CashTestClient.Status(client)).GetProperty("date").GetString()!;
        using (var closed = await CashTestClient.Close(client, today, 0m))
        {
            Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        }

        using var opened = await CashTestClient.Open(client, 5m);

        Assert.Equal(HttpStatusCode.Conflict, opened.StatusCode);
    }
}

internal static class CashTestClient
{
    public const string Url = "/api/cash-register/opening";

    public static async Task<HttpClient> Login(PostgresFixture fixture)
    {
        var client = fixture.Client();
        using var login = await Send(
            client,
            "/api/auth/login",
            new { username = "admin", password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        return client;
    }

    public static Task<JsonElement> Status(HttpClient client)
    {
        return client.GetFromJsonAsync<JsonElement>(Url);
    }

    public static async Task<HttpResponseMessage> Open(HttpClient client, decimal amount)
    {
        return await Send(
            client,
            Url,
            new { amount, date = (await Status(client)).GetProperty("date").GetString() }
        );
    }

    public static async Task<decimal> Drawer(HttpClient client)
    {
        return (await client.GetFromJsonAsync<JsonElement>("/api/cash-register/summary"))
            .GetProperty("expectedCashDrawer")
            .GetDecimal();
    }

    public static Task<HttpResponseMessage> Close(HttpClient client, string day, decimal cash)
    {
        return Send(
            client,
            "/api/reports/blind-close",
            new
            {
                date = day,
                countedCash = cash,
                countedCard = 0m,
                countedMbWay = 0m,
            }
        );
    }

    public static async Task<HttpResponseMessage> Send(HttpClient client, string url, object body)
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        return await client.SendAsync(request);
    }
}

public sealed class CashOpeningStaleSuggestionTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Cash_moved_on_a_day_without_close_warns_that_the_suggestion_may_be_out_of_date()
    {
        using var client = await CashTestClient.Login(fixture);
        var today = DateOnly.Parse((await CashTestClient.Status(client)).GetProperty("date").GetString()!);
        var closed = today.AddDays(-5);
        using (var close = await CashTestClient.Close(client, closed.ToString("yyyy-MM-dd"), 50m))
        {
            Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        }

        Assert.False(
            (await CashTestClient.Status(client)).GetProperty("movementsSinceLastClose").GetBoolean()
        );

        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Infrastructure.ApplicationDbContext>();
            db.CashMovements.Add(
                Domain.Entities.CashMovement.Create(
                    fixture.ClinicId,
                    Domain.Enums.CashMovementType.Income,
                    Domain.Enums.PaymentMethod.Cash,
                    10m,
                    "Dia sem fecho",
                    "teste",
                    new DateTimeOffset(today.AddDays(-2).ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero)
                )
            );
            await db.SaveChangesAsync();
        }

        var status = await CashTestClient.Status(client);
        Assert.True(status.GetProperty("movementsSinceLastClose").GetBoolean());
        Assert.Equal(50m, status.GetProperty("suggestedAmount").GetDecimal());
    }
}
