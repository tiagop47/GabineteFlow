using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace GabineteFlow.Api.Integration.Tests;

// Documented envelope: documentation.mailgun.com/docs/mailgun/user-manual/webhooks/webhook-payloads
// HTTPS is served by TestServer; the real receiver and PostgreSQL transaction run, with no provider sends.
public sealed class MailgunDeliveryReportTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Key = "local-test-webhook-signing-key";

    [PostgresFact]
    public async Task Erased_email_keeps_signed_recipient_verification_without_retaining_the_address()
    {
        await using var host = fixture.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Mailgun:WebhookSigningKey", Key);
            b.UseSetting("Mailgun:Domain", "mg.example.invalid");
            b.UseSetting("Communications:RecipientHashKey", "test-only-erasure-key-at-least-32-characters");
        });
        using var client = host.CreateClient(new() { BaseAddress = new("https://localhost") });
        Guid id;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var organization = await db
                .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
                .Select(x => x.OrganizationId)
                .SingleAsync();
            var patient = new Patient(organization, "Pessoa fictícia callback", DateTimeOffset.UtcNow);
            var message = OutboxMessage.Create(
                fixture.ClinicId,
                organization,
                "email",
                "receiver@example.invalid",
                patient.Name,
                "Assunto pessoal",
                "Conteúdo pessoal",
                Guid.NewGuid().ToString(),
                birthdayPatientId: patient.Id
            );
            message.MarkUnknown("timeout");
            db.AddRange(patient, message);
            await db.SaveChangesAsync();
            id = message.Id;
            await using var transaction = await db.Database.BeginTransactionAsync();
            await scope
                .ServiceProvider.GetRequiredService<ICommunicationPrivacyService>()
                .ErasePatientMessagesAsync(organization, patient.Id, default);
            await transaction.CommitAsync();
        }
        using var wrongContact = await client.PostAsJsonAsync(
            "/webhooks/communications/mailgun",
            Event(id, recipient: "other@example.invalid")
        );
        Assert.Equal(HttpStatusCode.OK, wrongContact.StatusCode);
        Assert.Equal(OutboxMessageStatus.Unknown, await StatusAsync(id));
        using var valid = await client.PostAsJsonAsync("/webhooks/communications/mailgun", Event(id));
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        Assert.Equal(OutboxMessageStatus.Delivered, await StatusAsync(id));
        await using var check = host.Services.CreateAsyncScope();
        var stored = await check
            .ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Set<OutboxMessage>()
            .AsNoTracking()
            .SingleAsync(x => x.Id == id);
        Assert.StartsWith(ErasedRecipient.Prefix, stored.Recipient);
        Assert.DoesNotContain("receiver", stored.Recipient);
        Assert.Null(stored.RecipientName);
        Assert.Empty(stored.Content);
    }

    private static JsonElement Event(
        Guid id,
        string type = "delivered",
        string severity = "permanent",
        string? token = null,
        string recipient = "receiver@example.invalid",
        bool testMode = false,
        long? signedAt = null,
        string key = Key
    )
    {
        var timestamp = (signedAt ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToString(
            System.Globalization.CultureInfo.InvariantCulture
        );
        token ??= Convert.ToHexString(RandomNumberGenerator.GetBytes(25));
        var signature = Convert.ToHexString(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(timestamp + token))
        );
        return JsonSerializer.SerializeToElement(
            new Dictionary<string, object>
            {
                ["signature"] = new
                {
                    timestamp,
                    token,
                    signature,
                },
                ["event-data"] = new Dictionary<string, object>
                {
                    ["event"] = type,
                    ["severity"] = severity,
                    ["id"] = Guid.NewGuid().ToString("N"),
                    ["timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 1,
                    ["domain"] = new { name = "mg.example.invalid" },
                    ["recipient"] = recipient,
                    ["flags"] = new Dictionary<string, object> { ["is-test-mode"] = testMode },
                    ["user-variables"] = new Dictionary<string, string> { ["gf-message"] = id.ToString("N") },
                },
            }
        );
    }

    [Fact]
    public void Authentication_rejects_wrong_keys_old_and_future_signatures_and_malformed_envelopes()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.True(MailgunDeliveryReports.Authentic(Event(Guid.NewGuid()), Key, now));
        Assert.False(MailgunDeliveryReports.Authentic(Event(Guid.NewGuid(), key: "wrong"), Key, now));
        Assert.False(
            MailgunDeliveryReports.Authentic(
                Event(Guid.NewGuid(), signedAt: now.AddDays(-2).ToUnixTimeSeconds()),
                Key,
                now
            )
        );
        Assert.False(
            MailgunDeliveryReports.Authentic(
                Event(Guid.NewGuid(), signedAt: now.AddMinutes(10).ToUnixTimeSeconds()),
                Key,
                now
            )
        );
        foreach (var text in new[] { "null", "[]", "{}", "{\"signature\":42}" })
            Assert.False(
                MailgunDeliveryReports.Authentic(JsonSerializer.Deserialize<JsonElement>(text), Key, now)
            );
    }

    [PostgresFact]
    public async Task Anonymous_signed_delivery_is_atomic_idempotent_and_cannot_be_replayed_for_another_message()
    {
        await using var host = fixture.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Mailgun:WebhookSigningKey", Key);
            b.UseSetting("Mailgun:Domain", "mg.example.invalid");
        });
        using var client = host.CreateClient(
            new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false }
        );
        var id = await CreateAsync(OutboxMessageStatus.Accepted);
        var packet = Event(id);
        var responses = await Task.WhenAll(
            Enumerable
                .Range(0, 5)
                .Select(_ => client.PostAsJsonAsync("/webhooks/communications/mailgun", packet))
        );
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        foreach (var response in responses)
            response.Dispose();
        Assert.Equal(OutboxMessageStatus.Delivered, await StatusAsync(id));
        var other = await CreateAsync(OutboxMessageStatus.Accepted);
        using var tampered = await client.PostAsJsonAsync(
            "/webhooks/communications/mailgun",
            Event(other, token: packet.GetProperty("signature").GetProperty("token").GetString())
        );
        Assert.Equal(HttpStatusCode.Unauthorized, tampered.StatusCode);
        Assert.Equal(OutboxMessageStatus.Accepted, await StatusAsync(other));
        using var lateFailure = await client.PostAsJsonAsync(
            "/webhooks/communications/mailgun",
            Event(id, "failed")
        );
        Assert.Equal(HttpStatusCode.OK, lateFailure.StatusCode);
        Assert.Equal(OutboxMessageStatus.Delivered, await StatusAsync(id));
        using var forged = await client.PostAsJsonAsync(
            "/webhooks/communications/mailgun",
            Event(other, key: "wrong")
        );
        Assert.Equal(HttpStatusCode.Unauthorized, forged.StatusCode);
        using var browserWrite = await client.PutAsJsonAsync("/api/communications/settings", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, browserWrite.StatusCode);
    }

    [PostgresFact]
    public async Task Unknown_is_resolved_without_resending_and_temporary_or_test_events_do_not_claim_delivery()
    {
        await using var host = fixture.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Mailgun:WebhookSigningKey", Key);
            b.UseSetting("Mailgun:Domain", "mg.example.invalid");
        });
        using var client = host.CreateClient(new() { BaseAddress = new("https://localhost") });
        var id = await CreateAsync(OutboxMessageStatus.Unknown);
        foreach (
            var packet in new[]
            {
                Event(id, "failed", "temporary"),
                Event(id, testMode: true),
                Event(id, recipient: "other@example.invalid"),
            }
        )
        {
            using var result = await client.PostAsJsonAsync("/webhooks/communications/mailgun", packet);
            Assert.Equal(HttpStatusCode.OK, result.StatusCode);
            Assert.Equal(OutboxMessageStatus.Unknown, await StatusAsync(id));
        }
        using var failure = await client.PostAsJsonAsync(
            "/webhooks/communications/mailgun",
            Event(id, "failed")
        );
        Assert.Equal(HttpStatusCode.OK, failure.StatusCode);
        Assert.Equal(OutboxMessageStatus.Failed, await StatusAsync(id));
        var processing = await CreateAsync(OutboxMessageStatus.Processing);
        var raced = Event(processing);
        await using var dispatchScope = fixture.Factory.Services.CreateAsyncScope();
        var dispatchDb = dispatchScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var inFlight = await dispatchDb.Set<OutboxMessage>().SingleAsync(x => x.Id == processing);
        using var first = await client.PostAsJsonAsync("/webhooks/communications/mailgun", raced);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(OutboxMessageStatus.Delivered, await StatusAsync(processing));
        inFlight.MarkAccepted("provider-after-callback", DateTimeOffset.UtcNow);
        await OutboxProcessor.PersistAsync(dispatchDb, inFlight, OutboxMessageStatus.Processing, default);
        Assert.Equal(OutboxMessageStatus.Delivered, await StatusAsync(processing));
        using var retry = await client.PostAsJsonAsync("/webhooks/communications/mailgun", raced);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(OutboxMessageStatus.Delivered, await StatusAsync(processing));
    }

    private async Task<Guid> CreateAsync(OutboxMessageStatus status)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var organization = await db.Set<ClinicOrganization>()
            .Where(x => x.ClinicId == fixture.ClinicId)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var message = OutboxMessage.Create(
            fixture.ClinicId,
            organization,
            "email",
            "receiver@example.invalid",
            null,
            "Consulta",
            "Mensagem de teste",
            Guid.NewGuid().ToString("N")
        );
        if (status == OutboxMessageStatus.Unknown)
            message.MarkUnknown("timeout");
        else if (status == OutboxMessageStatus.Processing)
            message.MarkProcessing();
        else
            message.MarkAccepted("provider", DateTimeOffset.UtcNow);
        db.Set<OutboxMessage>().Add(message);
        await db.SaveChangesAsync();
        return message.Id;
    }

    [PostgresFact]
    public async Task Callback_works_with_a_nonowner_runtime_role()
    {
        var id = await CreateAsync(OutboxMessageStatus.Unknown);
        var role = "gf_delivery_" + Guid.NewGuid().ToString("N");
        await using var owner = new NpgsqlConnection(fixture.Connection);
        await owner.OpenAsync();
        await using (
            var create = new NpgsqlCommand(
                $"""
                CREATE ROLE "{role}" LOGIN PASSWORD 'local-test-only' NOSUPERUSER NOBYPASSRLS;
                GRANT USAGE ON SCHEMA public, communications TO "{role}";
                GRANT SELECT, UPDATE ON communications.outbox_messages TO "{role}";
                GRANT SELECT, INSERT ON communications.webhook_receipts TO "{role}";
                """,
                owner
            )
        )
            await create.ExecuteNonQueryAsync();
        try
        {
            await using var source = NpgsqlDataSource.Create(
                new NpgsqlConnectionStringBuilder(fixture.Connection)
                {
                    Username = role,
                    Password = "local-test-only",
                    MaxPoolSize = 1,
                }.ConnectionString
            );
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["Mailgun:WebhookSigningKey"] = Key,
                        ["Mailgun:Domain"] = "mg.example.invalid",
                    }
                )
                .Build();
            var receiver = new MailgunDeliveryReports(source, configuration, TimeProvider.System);
            Assert.Equal(200, await receiver.ReceiveAsync(Event(id), default));
            Assert.Equal(OutboxMessageStatus.Delivered, await StatusAsync(id));
        }
        finally
        {
            await using var drop = new NpgsqlCommand(
                $"DROP OWNED BY \"{role}\"; DROP ROLE \"{role}\";",
                owner
            );
            await drop.ExecuteNonQueryAsync();
        }
    }

    private async Task<OutboxMessageStatus> StatusAsync(Guid id)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        return await scope
            .ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Set<OutboxMessage>()
            .Where(x => x.Id == id)
            .Select(x => x.Status)
            .SingleAsync();
    }
}
