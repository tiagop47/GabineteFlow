using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class GiftVoucherTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Issuing_a_voucher_records_the_cash_once_and_replays_by_key()
    {
        using var client = await Login();
        var before = await Summary(client);
        var key = Guid.NewGuid().ToString();

        using var issued = await Issue(client, 100m, "Card", key, recipient: "Maria Silva");
        Assert.Equal(HttpStatusCode.Created, issued.StatusCode);
        Assert.Equal("false", issued.Headers.GetValues("Idempotency-Replayed").Single());
        var voucher = await issued.Content.ReadFromJsonAsync<JsonElement>();
        var id = voucher.GetProperty("id").GetGuid();
        var code = voucher.GetProperty("code").GetString();
        Assert.Equal("VALE-", code![..5]);
        Assert.Equal(100m, voucher.GetProperty("initialAmount").GetDecimal());
        Assert.Equal(100m, voucher.GetProperty("remainingAmount").GetDecimal());
        Assert.Equal("Active", voucher.GetProperty("status").GetString());
        Assert.Equal(1, voucher.GetProperty("version").GetInt32());
        var entry = Assert.Single(voucher.GetProperty("entries").EnumerateArray());
        Assert.Equal("Issue", entry.GetProperty("kind").GetString());
        Assert.Equal(100m, entry.GetProperty("delta").GetDecimal());
        Assert.Equal(100m, entry.GetProperty("balanceAfter").GetDecimal());

        Assert.Equal(100m, Delta(before, await Summary(client), "totalCardIncome"));

        using var replayed = await Issue(client, 100m, "Card", key, recipient: "Maria Silva");
        Assert.Equal(HttpStatusCode.OK, replayed.StatusCode);
        Assert.Equal("true", replayed.Headers.GetValues("Idempotency-Replayed").Single());
        Assert.Equal(
            id,
            (await replayed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid()
        );
        Assert.Equal(100m, Delta(before, await Summary(client), "totalCardIncome"));

        using var mismatch = await Issue(client, 50m, "Card", key);
        Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);

        using var missingKey = await Issue(client, 10m, "Cash", null);
        Assert.Equal(HttpStatusCode.BadRequest, missingKey.StatusCode);

        using var byCode = await client.GetAsync($"/api/gift-vouchers/by-code/{code}");
        Assert.Equal(HttpStatusCode.OK, byCode.StatusCode);
        Assert.Equal(id, (await byCode.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());

        using var lower = await client.GetAsync($"/api/gift-vouchers/by-code/{code!.ToLowerInvariant()}");
        Assert.Equal(HttpStatusCode.OK, lower.StatusCode);

        using var unknown = await client.GetAsync($"/api/gift-vouchers/by-code/VALE-AAAA-AAAA");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        var list = await client.GetFromJsonAsync<JsonElement[]>(
            "/api/gift-vouchers?query=maria&status=Active"
        );
        Assert.Contains(list!, x => x.GetProperty("id").GetGuid() == id);
    }

    [PostgresFact]
    public async Task Partial_redemption_never_moves_cash_again_and_replays_by_key()
    {
        using var client = await Login();
        var before = await Summary(client);
        var voucher = await IssueVoucher(client, 100m, "Cash");
        var movements = await MovementCount();

        using var redeemed = await Redeem(client, voucher.Id, 40m, voucher.Version, "key-redeem-1");
        Assert.Equal(HttpStatusCode.OK, redeemed.StatusCode);
        Assert.Equal("false", redeemed.Headers.GetValues("Idempotency-Replayed").Single());
        var view = await redeemed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(60m, view.GetProperty("remainingAmount").GetDecimal());
        Assert.Equal(2, view.GetProperty("version").GetInt32());
        Assert.Equal("Active", view.GetProperty("status").GetString());
        Assert.Equal(2, view.GetProperty("entries").GetArrayLength());
        var redeemEntry = view.GetProperty("entries")[1];
        Assert.Equal("Redeem", redeemEntry.GetProperty("kind").GetString());
        Assert.Equal(-40m, redeemEntry.GetProperty("delta").GetDecimal());
        Assert.Equal(60m, redeemEntry.GetProperty("balanceAfter").GetDecimal());

        // Redemption moves no money: the register only ever saw the issue income.
        Assert.Equal(movements, await MovementCount());
        Assert.Equal(100m, Delta(before, await Summary(client), "totalCashIncome"));

        using var replayed = await Redeem(client, voucher.Id, 40m, 1, "key-redeem-1");
        Assert.Equal(HttpStatusCode.OK, replayed.StatusCode);
        Assert.Equal("true", replayed.Headers.GetValues("Idempotency-Replayed").Single());
        Assert.Equal(
            60m,
            (await replayed.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("remainingAmount")
                .GetDecimal()
        );
        Assert.Equal(movements, await MovementCount());

        using var reused = await Redeem(client, voucher.Id, 40m, 2, "key-redeem-1");
        // Same key, same voucher and amount: still a replay even with the current version.
        Assert.Equal(HttpStatusCode.OK, reused.StatusCode);

        using var stale = await Redeem(client, voucher.Id, 10m, 1, "key-redeem-2");
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);

        using var over = await Redeem(client, voucher.Id, 60.01m, 2, "key-redeem-3");
        Assert.Equal(HttpStatusCode.Conflict, over.StatusCode);

        using var rest = await Redeem(client, voucher.Id, 60m, 2, "key-redeem-4");
        Assert.Equal(HttpStatusCode.OK, rest.StatusCode);
        var done = await rest.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0m, done.GetProperty("remainingAmount").GetDecimal());
        Assert.Equal("Redeemed", done.GetProperty("status").GetString());

        using var afterDone = await Redeem(client, voucher.Id, 1m, 3, "key-redeem-5");
        Assert.Equal(HttpStatusCode.Conflict, afterDone.StatusCode);

        using var noKey = await Send(
            client,
            HttpMethod.Post,
            $"/api/gift-vouchers/{voucher.Id}/redeem",
            new { amount = 1m, version = 3 }
        );
        Assert.Equal(HttpStatusCode.BadRequest, noKey.StatusCode);
    }

    [PostgresFact]
    public async Task Voiding_an_unused_voucher_refunds_the_register_once()
    {
        using var client = await Login();
        var before = await Summary(client);
        var voucher = await IssueVoucher(client, 50m, "MbWay");
        var movements = await MovementCount();

        using var voided = await VoidVoucher(client, voucher.Id, voucher.Version, "Emitido por engano");
        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        var view = await voided.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Voided", view.GetProperty("status").GetString());
        Assert.Equal("Emitido por engano", view.GetProperty("voidReason").GetString());
        Assert.Equal(0m, view.GetProperty("remainingAmount").GetDecimal());
        Assert.Equal(2, view.GetProperty("version").GetInt32());
        Assert.Equal(2, view.GetProperty("entries").GetArrayLength());
        var voidEntry = view.GetProperty("entries")[1];
        Assert.Equal("Void", voidEntry.GetProperty("kind").GetString());
        Assert.Equal(-50m, voidEntry.GetProperty("delta").GetDecimal());
        Assert.Equal(0m, voidEntry.GetProperty("balanceAfter").GetDecimal());

        // Issue income plus one refund expense: exactly two movements, nothing duplicated.
        Assert.Equal(movements + 1, await MovementCount());
        var after = await Summary(client);
        // The refund nets against the method income, exactly like a voided sale.
        Assert.Equal(0m, Delta(before, after, "totalMbWayIncome"));
        Assert.Equal(0m, Delta(before, after, "totalExpense"));

        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var refund = await db
                .CashMovements.AsNoTracking()
                .SingleAsync(x =>
                    x.ClinicId == fixture.ClinicId
                    && x.GiftVoucherId == voucher.Id
                    && x.Type == CashMovementType.Expense
                );
            Assert.Equal($"Anulação de vale {voucher.Code}", refund.Description);
            Assert.Null(refund.IdempotencyKey);
            var voidLedger = await db
                .GiftVoucherLedgerEntries.AsNoTracking()
                .SingleAsync(x =>
                    x.ClinicId == fixture.ClinicId
                    && x.VoucherId == voucher.Id
                    && x.Kind == GiftVoucherLedgerKind.Void
                );
            Assert.Null(voidLedger.IdempotencyKey);
        }

        using var again = await VoidVoucher(
            client,
            voucher.Id,
            view.GetProperty("version").GetInt32(),
            "Outra vez"
        );
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        using var reception = await Login("reception");
        var other = await IssueVoucher(reception, 10m, "Cash");
        using var forbidden = await VoidVoucher(reception, other.Id, other.Version, "Sem permissão");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [PostgresFact]
    public async Task A_partially_redeemed_voucher_cannot_be_voided()
    {
        using var client = await Login();
        var voucher = await IssueVoucher(client, 80m, "Card");
        (await Redeem(client, voucher.Id, 25m, voucher.Version, "key-partial")).Dispose();

        using var voided = await VoidVoucher(client, voucher.Id, 2, "Já houve resgate");
        Assert.Equal(HttpStatusCode.Conflict, voided.StatusCode);
    }

    [PostgresFact]
    public async Task Voiding_a_voucher_nets_daily_summary_revenue_to_match_cash_register()
    {
        using var client = await Login();
        var beforeCash = await Summary(client);
        var beforeDaily = await DailySummary(client);

        var voucher = await IssueVoucher(client, 75m, "Card");
        var midCash = await Summary(client);
        var midDaily = await DailySummary(client);
        Assert.Equal(
            midCash.GetProperty("totalIncome").GetDecimal(),
            midDaily.GetProperty("revenue").GetProperty("total").GetDecimal()
        );
        Assert.Equal(
            75m,
            midDaily.GetProperty("revenue").GetProperty("total").GetDecimal()
                - beforeDaily.GetProperty("revenue").GetProperty("total").GetDecimal()
        );

        using var voided = await VoidVoucher(client, voucher.Id, voucher.Version, "Anulação teste resumo");
        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);

        var afterCash = await Summary(client);
        var afterDaily = await DailySummary(client);
        Assert.Equal(
            afterCash.GetProperty("totalIncome").GetDecimal(),
            afterDaily.GetProperty("revenue").GetProperty("total").GetDecimal()
        );
        Assert.Equal(0m, Delta(beforeCash, afterCash, "totalIncome"));
        Assert.Equal(
            0m,
            afterDaily.GetProperty("revenue").GetProperty("total").GetDecimal()
                - beforeDaily.GetProperty("revenue").GetProperty("total").GetDecimal()
        );
    }

    [PostgresFact]
    public async Task Redeem_enforces_two_decimals_and_reference_replay_and_search_handles_accents_and_wildcards()
    {
        using var client = await Login();
        using var issued = await Issue(
            client,
            60m,
            "Cash",
            Guid.NewGuid().ToString(),
            recipient: "João Conceição"
        );
        Assert.Equal(HttpStatusCode.Created, issued.StatusCode);
        var created = await issued.Content.ReadFromJsonAsync<JsonElement>();
        var id = created.GetProperty("id").GetGuid();

        using var threeDecimals = await Redeem(client, id, 10.005m, 1, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.BadRequest, threeDecimals.StatusCode);

        var redeemKey = Guid.NewGuid().ToString();
        using var first = await Redeem(client, id, 20m, 1, redeemKey, reference: "Venda #42");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        using var sameRefReplay = await Redeem(client, id, 20m, 1, redeemKey, reference: "  Venda #42  ");
        Assert.Equal(HttpStatusCode.OK, sameRefReplay.StatusCode);
        Assert.Equal("true", sameRefReplay.Headers.GetValues("Idempotency-Replayed").Single());

        using var differentRef = await Redeem(client, id, 20m, 1, redeemKey, reference: "Venda #99");
        Assert.Equal(HttpStatusCode.Conflict, differentRef.StatusCode);

        var unaccented = await client.GetFromJsonAsync<JsonElement[]>(
            "/api/gift-vouchers?query=" + Uri.EscapeDataString("joao conceicao")
        );
        Assert.Contains(unaccented!, x => x.GetProperty("id").GetGuid() == id);

        var percentSearch = await client.GetFromJsonAsync<JsonElement[]>(
            "/api/gift-vouchers?query=" + Uri.EscapeDataString("%")
        );
        Assert.DoesNotContain(percentSearch!, x => x.GetProperty("id").GetGuid() == id);

        var underscoreSearch = await client.GetFromJsonAsync<JsonElement[]>(
            "/api/gift-vouchers?query=" + Uri.EscapeDataString("_")
        );
        Assert.DoesNotContain(underscoreSearch!, x => x.GetProperty("id").GetGuid() == id);
    }

    [PostgresFact]
    public async Task Vouchers_stay_inside_their_clinic()
    {
        using var client = await Login();
        var voucher = await IssueVoucher(client, 30m, "Cash");
        var otherClinic = Guid.NewGuid();

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IGiftVoucherRepository>();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        Assert.False(await db.GiftVouchers.AnyAsync(x => x.ClinicId == otherClinic && x.Id == voucher.Id));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            repository.GetByCodeAsync(otherClinic, voucher.Code, CancellationToken.None)
        );
        await Assert.ThrowsAsync<NotFoundException>(() =>
            repository.RedeemAsync(
                new ClinicContext(otherClinic, "actor"),
                voucher.Id,
                new RedeemGiftVoucherRequest(1m, 1),
                "other-key",
                CancellationToken.None
            )
        );
        await Assert.ThrowsAsync<NotFoundException>(() =>
            repository.VoidAsync(
                new ClinicContext(otherClinic, "actor"),
                voucher.Id,
                new VoidGiftVoucherRequest("Motivo", 1),
                CancellationToken.None
            )
        );
    }

    private sealed record IssuedVoucher(Guid Id, string Code, int Version);

    private static async Task<IssuedVoucher> IssueVoucher(
        HttpClient client,
        decimal amount,
        string method,
        string? key = null
    )
    {
        using var response = await Issue(client, amount, method, key ?? Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var view = await response.Content.ReadFromJsonAsync<JsonElement>();
        return new IssuedVoucher(
            view.GetProperty("id").GetGuid(),
            view.GetProperty("code").GetString()!,
            view.GetProperty("version").GetInt32()
        );
    }

    private static Task<HttpResponseMessage> Issue(
        HttpClient client,
        decimal amount,
        string method,
        string? key,
        string? recipient = null
    )
    {
        return Send(
            client,
            HttpMethod.Post,
            "/api/gift-vouchers",
            new
            {
                amount,
                paymentMethod = method,
                recipientName = recipient,
            },
            key
        );
    }

    private static Task<HttpResponseMessage> Redeem(
        HttpClient client,
        Guid id,
        decimal amount,
        int version,
        string? key,
        string? reference = null
    )
    {
        return Send(
            client,
            HttpMethod.Post,
            $"/api/gift-vouchers/{id}/redeem",
            new
            {
                amount,
                version,
                reference,
            },
            key
        );
    }

    private static Task<HttpResponseMessage> VoidVoucher(
        HttpClient client,
        Guid id,
        int version,
        string reason
    )
    {
        return Send(client, HttpMethod.Post, $"/api/gift-vouchers/{id}/void", new { reason, version });
    }

    private async Task<int> MovementCount()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.CashMovements.CountAsync(x => x.ClinicId == fixture.ClinicId);
    }

    private static decimal Delta(JsonElement before, JsonElement after, string field)
    {
        return after.GetProperty(field).GetDecimal() - before.GetProperty(field).GetDecimal();
    }

    private static Task<JsonElement> Summary(HttpClient client)
    {
        return client.GetFromJsonAsync<JsonElement>("/api/cash-register/summary");
    }

    private static Task<JsonElement> DailySummary(HttpClient client)
    {
        return client.GetFromJsonAsync<JsonElement>("/api/reports/daily-summary");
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
