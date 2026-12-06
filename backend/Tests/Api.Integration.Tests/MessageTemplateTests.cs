using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Communications;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

// Message templates and the communications page read only the database: nothing sample or simulated.
public sealed class MessageTemplateTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Templates_are_persisted_versioned_and_validated()
    {
        var staff = await Login();
        var name = "Lembrete " + Guid.NewGuid().ToString("N")[..8];
        using var created = await Send(
            staff,
            HttpMethod.Post,
            "/api/communications/templates",
            new SaveMessageTemplate(
                name,
                "sms",
                "ignorado em sms",
                "Olá {{nome_paciente}}, consulta {{data_consulta}}."
            )
        );
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var template = (await created.Content.ReadFromJsonAsync<MessageTemplateView>())!;
        Assert.Null(template.Subject);

        var listed = await staff.GetFromJsonAsync<MessageTemplateView[]>("/api/communications/templates");
        Assert.Contains(listed!, x => x.Id == template.Id && x.Body == template.Body);

        using var updated = await Send(
            staff,
            HttpMethod.Put,
            $"/api/communications/templates/{template.Id}",
            new SaveMessageTemplate(
                name,
                "email",
                "Consulta",
                "Texto novo",
                Active: false,
                Version: template.Version
            )
        );
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var saved = (await updated.Content.ReadFromJsonAsync<MessageTemplateView>())!;
        Assert.Equal(("email", "Consulta", false), (saved.Channel, saved.Subject, saved.Active));
        Assert.True(saved.Version > template.Version);

        // The page that loaded the old version cannot overwrite the newer one.
        using var stale = await Send(
            staff,
            HttpMethod.Put,
            $"/api/communications/templates/{template.Id}",
            new SaveMessageTemplate(name, "sms", null, "Antigo", Version: template.Version)
        );
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);

        using var invalid = await Send(
            staff,
            HttpMethod.Post,
            "/api/communications/templates",
            new SaveMessageTemplate(name, "whatsapp", null, "x")
        );
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [PostgresFact]
    public async Task Concurrent_template_create_replays_one_template_and_audit_entry()
    {
        const string url = "/api/communications/templates";
        using var staff = await Login();
        var key = Guid.NewGuid();
        var input = new SaveMessageTemplate($"Modelo {key:N}", "sms", null, "Teste");
        var replies = await Task.WhenAll(
            Enumerable.Range(0, 4).Select(_ => Send(staff, HttpMethod.Post, url, input, key))
        );
        try
        {
            Assert.All(replies, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
            var saved = await Task.WhenAll(
                replies.Select(x => x.Content.ReadFromJsonAsync<MessageTemplateView>())
            );
            var id = Assert.Single(saved.Select(x => x!.Id).Distinct());

            using var conflict = await Send(
                staff,
                HttpMethod.Post,
                url,
                input with
                {
                    Body = "Diferente",
                },
                key
            );
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Single(
                await db
                    .AuditEntries.Where(x => x.ResourceId == id && x.Action == "MessageTemplate.Created")
                    .ToListAsync()
            );
        }
        finally
        {
            foreach (var reply in replies)
                reply.Dispose();
        }
    }

    [PostgresFact]
    public async Task Communications_balance_refresh_requires_session_and_csrf_and_allows_reception()
    {
        const string url = "/api/communications/sms-balance/refresh";
        const string statusUrl = "/api/communications/sms-balance";
        using var client = fixture.Client();
        using var anonymous = await Send(client, HttpMethod.Post, url, null);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var anonymousStatus = await client.GetAsync(statusUrl);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousStatus.StatusCode);

        using var login = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = "reception", password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        using var noCsrf = await client.PostAsync(url, null);
        Assert.Equal(HttpStatusCode.BadRequest, noCsrf.StatusCode);

        using var refresh = await Send(client, HttpMethod.Post, url, null);
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
        var balance = await refresh.Content.ReadFromJsonAsync<SmsBalanceView>();
        Assert.Equal("desconhecido", balance!.SmsBalanceStatus);
        Assert.Null(balance.SmsCreditsAvailable);
        Assert.Null(balance.SmsBalanceReadAt);
        Assert.Null(balance.SmsBalanceCheckedAt);
        Assert.NotEmpty(balance.SmsBalanceMessage!);
        var status = await client.GetFromJsonAsync<SmsBalanceView>(statusUrl);
        Assert.Equal(balance, status);

        var summary = await client.GetFromJsonAsync<CommunicationsSummaryDto>("/api/communications/summary");
        Assert.Equal(balance.SmsBalanceStatus, summary!.SmsBalanceStatus);
        Assert.Equal(balance.SmsBalanceMessage, summary.SmsBalanceMessage);
        Assert.Null(summary.SmsBalanceReadAt);
        Assert.Null(summary.SmsBalanceCheckedAt);
    }

    [PostgresFact]
    public async Task Communications_balance_refresh_denies_practitioner_even_with_csrf()
    {
        const string username = "sms-balance-practitioner";
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Setup:Username"] = username,
                    ["Setup:Password"] = fixture.Password,
                    ["Setup:Role"] = "Practitioner",
                }
            )
            .Build();
        await GabineteFlow.Api.Setup.BootstrapAsync(fixture.Factory.Services, config, fixture.ClinicId);
        using var client = fixture.Client();
        using var login = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username, password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);

        using var response = await Send(
            client,
            HttpMethod.Post,
            "/api/communications/sms-balance/refresh",
            null
        );
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [PostgresFact]
    public async Task Summary_preview_comes_from_real_records_and_logs_do_not_hide_errors()
    {
        var staff = await Login();
        var summary = await staff.GetFromJsonAsync<JsonElement>("/api/communications/summary");
        Assert.False(summary.GetProperty("sendingEnabled").GetBoolean());
        // Communications:Delivery:Mode is Off unless configured; each channel says what it still needs.
        Assert.Equal("Off", summary.GetProperty("mode").GetString());
        var channels = summary.GetProperty("channels").EnumerateArray().ToList();
        Assert.Equal(["sms", "email"], channels.Select(c => c.GetProperty("channel").GetString()));
        Assert.All(channels, c => Assert.False(c.GetProperty("ready").GetBoolean()));
        Assert.All(channels, c => Assert.NotEmpty(c.GetProperty("missing").EnumerateArray()));
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("smsCreditsAvailable").ValueKind);
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("smsCreditsTotal").ValueKind);
        var preview = summary.GetProperty("previewContext");
        foreach (
            var invented in new[]
            {
                "Nome do Paciente",
                "paciente@exemplo.pt",
                "912 345 678",
                "Consulta Geral",
                "Profissional Clínico",
            }
        )
            Assert.DoesNotContain(invented, preview.GetRawText());
        Assert.False(string.IsNullOrWhiteSpace(preview.GetProperty("nomeGabinete").GetString()));
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync("/api/communications/logs")).StatusCode);
    }

    private async Task<HttpClient> Login()
    {
        var staff = fixture.Client();
        using var login = await Send(
            staff,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = "admin", password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        return staff;
    }

    private static async Task<HttpResponseMessage> Send(
        HttpClient client,
        HttpMethod method,
        string url,
        object? body,
        Guid? idempotencyKey = null
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        var request = new HttpRequestMessage(method, url)
        {
            Content = body is null ? null : JsonContent.Create(body),
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        if (idempotencyKey is { } key)
            request.Headers.Add("Idempotency-Key", key.ToString());
        return await client.SendAsync(request);
    }
}
