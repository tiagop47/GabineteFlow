using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class CashClosureTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task A_day_closes_once_and_the_saved_figures_stay_after_later_movements()
    {
        using var client = await LoginAsync();
        var day = Day();

        using (var empty = await client.GetAsync($"/api/reports/blind-close/{day}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, empty.StatusCode);
        }

        using var first = await CloseAsync(client, day, 10m);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(
            "Sobra",
            (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString()
        );

        // The expected values are known now: the count cannot be redone to match them.
        using var second = await CloseAsync(client, day, 0m);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);

        var saved = await client.GetFromJsonAsync<JsonElement>($"/api/reports/blind-close/{day}");
        Assert.Equal(10m, saved.GetProperty("countedCash").GetDecimal());
        Assert.Equal(day, saved.GetProperty("date").GetString());
    }

    [PostgresFact]
    public async Task Concurrent_closes_of_one_day_have_one_winner()
    {
        using var client = await LoginAsync();
        using var other = await LoginAsync();
        var day = Day();

        var results = await Task.WhenAll(CloseAsync(client, day, 1m), CloseAsync(other, day, 2m));

        Assert.Single(results, x => x.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, x => x.StatusCode == HttpStatusCode.Conflict);
    }

    [PostgresFact]
    public async Task Reopening_needs_a_reason_is_audited_and_keeps_the_history()
    {
        using var client = await LoginAsync();
        var day = Day();
        (await CloseAsync(client, day, 5m)).Dispose();

        using (
            var noReason = await SendAsync(
                client,
                $"/api/reports/blind-close/{day}/reopen",
                new { reason = " " }
            )
        )
        {
            Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        }

        using (
            var reopened = await SendAsync(
                client,
                $"/api/reports/blind-close/{day}/reopen",
                new { reason = "Contagem errada" }
            )
        )
        {
            Assert.Equal(HttpStatusCode.NoContent, reopened.StatusCode);
        }

        using (
            var again = await SendAsync(
                client,
                $"/api/reports/blind-close/{day}/reopen",
                new { reason = "De novo" }
            )
        )
        {
            Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        }

        using var corrected = await CloseAsync(client, day, 7m);
        Assert.Equal(HttpStatusCode.OK, corrected.StatusCode);

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var date = DateOnly.Parse(day);
        var rows = await db.CashClosures.AsNoTracking().Where(x => x.Date == date).ToListAsync();
        Assert.Equal(2, rows.Count);
        var old = Assert.Single(rows, x => x.ReopenedAt != null);
        Assert.Equal(5m, old.CountedCash);
        Assert.Equal("Contagem errada", old.ReopenReason);
        Assert.Contains(
            await db
                .AuditEntries.AsNoTracking()
                .Where(x => x.ResourceId == old.Id)
                .Select(x => x.Action)
                .ToListAsync(),
            action => action == "CashClosure.Reopened"
        );
    }

    // Past days only: closing a future date is refused, so fixtures must stay on or before today.
    private static string Day()
    {
        return DateOnly
            .FromDateTime(DateTime.UtcNow)
            .AddDays(-Random.Shared.Next(1, 3000))
            .ToString("yyyy-MM-dd");
    }

    private async Task<HttpClient> LoginAsync()
    {
        var client = fixture.Client();
        using var login = await SendAsync(
            client,
            "/api/auth/login",
            new { username = "admin", password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        return client;
    }

    private static Task<HttpResponseMessage> CloseAsync(HttpClient client, string day, decimal cash)
    {
        return SendAsync(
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

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string url, object body)
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        return await client.SendAsync(request);
    }
}
