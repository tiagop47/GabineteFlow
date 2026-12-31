using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace GabineteFlow.Api.Integration.Tests;

// Svix signs "{svix-id}.{svix-timestamp}.{raw body}" with the whsec_ Base64 key.
// The real receiver and PostgreSQL transaction run; no provider is ever contacted.
public sealed class ResendDeliveryReportTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly byte[] KeyBytes = "local-test-webhook-signing-key-32b!"u8.ToArray();
    private static readonly string Secret = "whsec_" + Convert.ToBase64String(KeyBytes);
    private static readonly string[] ForeignRecipients = ["receiver@example.invalid"];

    private static string Signature(string svixId, string timestamp, byte[] body, byte[]? key = null)
    {
        // Svix signs the UTF-8 "{id}.{timestamp}." prefix concatenated with the exact raw body bytes.
        var prefix = Encoding.UTF8.GetBytes($"{svixId}.{timestamp}.");
        var signed = new byte[prefix.Length + body.Length];
        prefix.CopyTo(signed, 0);
        body.CopyTo(signed, prefix.Length);
        return Convert.ToBase64String(HMACSHA256.HashData(key ?? KeyBytes, signed));
    }

    private static string V1(string svixId, string timestamp, byte[] body, byte[]? key = null)
    {
        return "v1," + Signature(svixId, timestamp, body, key);
    }

    private static byte[] Bytes(string body)
    {
        return Encoding.UTF8.GetBytes(body);
    }

    private static string Event(
        Guid id,
        string type = "email.delivered",
        string recipient = "receiver@example.invalid",
        bool arrayTags = false,
        string? tagValue = null
    )
    {
        var value = tagValue ?? id.ToString("N");
        object tags = arrayTags
            ? new[] { new { name = "gf-message", value } }
            : new Dictionary<string, string> { ["gf-message"] = value };
        return JsonSerializer.Serialize(
            new
            {
                type,
                created_at = DateTimeOffset.UtcNow,
                data = new
                {
                    email_id = Guid.NewGuid().ToString("N"),
                    from = "no-reply@example.invalid",
                    to = new[] { recipient },
                    subject = "Consulta",
                    tags,
                },
            }
        );
    }

    private static async Task<HttpResponseMessage> PostAsync(
        HttpClient client,
        string body,
        string path = "/webhooks/communications/resend",
        string? svixId = null,
        string? timestamp = null,
        string? signature = null,
        bool omitSignature = false,
        byte[]? rawBody = null
    )
    {
        var bytes = rawBody ?? Bytes(body);
        svixId ??= "msg_" + Guid.NewGuid().ToString("N");
        timestamp ??= DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(bytes) };
        request.Headers.Add("svix-id", svixId);
        request.Headers.Add("svix-timestamp", timestamp);
        if (!omitSignature)
        {
            request.Headers.Add("svix-signature", signature ?? V1(svixId, timestamp, bytes));
        }

        return await client.SendAsync(request);
    }

    private async Task<Guid> CreateAsync(
        OutboxMessageStatus status,
        Guid? clinicId = null,
        Guid? organizationId = null
    )
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var clinic = clinicId ?? fixture.ClinicId;
        var organization =
            organizationId
            ?? await db.Set<ClinicOrganization>()
                .Where(x => x.ClinicId == clinic)
                .Select(x => x.OrganizationId)
                .SingleAsync();
        var message = OutboxMessage.Create(
            clinic,
            organization,
            "email",
            "receiver@example.invalid",
            null,
            "Consulta",
            "Mensagem de teste",
            Guid.NewGuid().ToString("N")
        );
        if (status == OutboxMessageStatus.Unknown)
        {
            message.MarkUnknown("timeout");
        }
        else if (status == OutboxMessageStatus.Processing)
        {
            message.MarkProcessing();
        }
        else
        {
            message.MarkAccepted("provider", DateTimeOffset.UtcNow);
        }

        db.Set<OutboxMessage>().Add(message);
        await db.SaveChangesAsync();
        return message.Id;
    }

    private async Task SetDeliveredAsync(Guid id)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var message = await db.Set<OutboxMessage>().SingleAsync(x => x.Id == id);
        message.MarkDelivered("provider", DateTimeOffset.UtcNow.AddMinutes(-1));
        await db.SaveChangesAsync();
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

    [Fact]
    public void Signing_key_decodes_whsec_base64_and_rejects_malformed_values()
    {
        Assert.True(ResendDeliveryReports.TryDecodeSvixSecret(Secret, out var key));
        Assert.Equal(KeyBytes, key);
        Assert.True(
            ResendDeliveryReports.TryDecodeSvixSecret(Convert.ToBase64String(KeyBytes), out var bare)
        );
        Assert.Equal(KeyBytes, bare);
        Assert.False(ResendDeliveryReports.TryDecodeSvixSecret("whsec_!!!not-base64!!!", out var malformed));
        Assert.Null(malformed);
        Assert.False(ResendDeliveryReports.TryDecodeSvixSecret(null, out _));
        Assert.False(ResendDeliveryReports.TryDecodeSvixSecret("  ", out _));
    }

    [Fact]
    public void Authentic_enforces_the_signed_body_timestamp_window_and_v1_entries()
    {
        var now = DateTimeOffset.UtcNow;
        var body = Bytes(Event(Guid.NewGuid()));
        var id = "msg_test";

        string Ts(long offset)
        {
            return (now.ToUnixTimeSeconds() + offset).ToString(CultureInfo.InvariantCulture);
        }

        string Sig(string ts, byte[]? key = null)
        {
            return "v1," + Signature(id, ts, body, key);
        }

        Assert.True(ResendDeliveryReports.Authentic(body, id, Ts(0), Sig(Ts(0)), KeyBytes, now));
        Assert.True(ResendDeliveryReports.Authentic(body, id, Ts(-300), Sig(Ts(-300)), KeyBytes, now));
        Assert.True(ResendDeliveryReports.Authentic(body, id, Ts(300), Sig(Ts(300)), KeyBytes, now));
        Assert.False(ResendDeliveryReports.Authentic(body, id, Ts(-301), Sig(Ts(-301)), KeyBytes, now));
        Assert.False(ResendDeliveryReports.Authentic(body, id, Ts(301), Sig(Ts(301)), KeyBytes, now));
        Assert.False(
            ResendDeliveryReports.Authentic(
                body,
                id,
                Ts(0),
                Sig(Ts(0), "wrong-key-32-bytes-padding!!!!!!"u8.ToArray()),
                KeyBytes,
                now
            )
        );
        // Any v1 entry may match; other versions and malformed entries are ignored.
        var good = Signature(id, Ts(0), body);
        Assert.True(
            ResendDeliveryReports.Authentic(
                body,
                id,
                Ts(0),
                $"v1a,{Convert.ToBase64String(new byte[32])} v1,{good}",
                KeyBytes,
                now
            )
        );
        Assert.False(
            ResendDeliveryReports.Authentic(body, id, Ts(0), $"v1a,{good} v2,{good}", KeyBytes, now)
        );
        // The signature covers the exact raw body: one changed byte fails.
        Assert.False(
            ResendDeliveryReports.Authentic(
                Bytes(Encoding.UTF8.GetString(body) + " "),
                id,
                Ts(0),
                "v1," + good,
                KeyBytes,
                now
            )
        );
        Assert.False(ResendDeliveryReports.Authentic(body, id, "not-a-number", "v1," + good, KeyBytes, now));
    }

    [PostgresFact]
    public async Task Delivered_and_bounced_events_update_the_outbox_exactly_once()
    {
        await using var host = fixture.Factory.WithWebHostBuilder(b =>
            b.UseSetting("Resend:WebhookSigningSecret", Secret)
        );
        using var client = host.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        var delivered = await CreateAsync(OutboxMessageStatus.Unknown);
        var bounced = await CreateAsync(OutboxMessageStatus.Accepted);
        var complained = await CreateAsync(OutboxMessageStatus.Processing);
        var ignored = await CreateAsync(OutboxMessageStatus.Accepted);

        // Both documented tag shapes authenticate the same message id.
        using var ok = await PostAsync(client, Event(delivered));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(OutboxMessageStatus.Delivered, await StatusAsync(delivered));
        using var okArray = await PostAsync(client, Event(bounced, "email.bounced", arrayTags: true));
        Assert.Equal(HttpStatusCode.OK, okArray.StatusCode);
        Assert.Equal(OutboxMessageStatus.Failed, await StatusAsync(bounced));
        using var okComplaint = await PostAsync(client, Event(complained, "email.complained"));
        Assert.Equal(HttpStatusCode.OK, okComplaint.StatusCode);
        Assert.Equal(OutboxMessageStatus.Failed, await StatusAsync(complained));
        using var opened = await PostAsync(client, Event(ignored, "email.opened"));
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        Assert.Equal(OutboxMessageStatus.Accepted, await StatusAsync(ignored));
    }

    [PostgresFact]
    public async Task A_signed_bounce_is_counted_once_in_communications_health()
    {
        await using var host = fixture.Factory.WithWebHostBuilder(b =>
            b.UseSetting("Resend:WebhookSigningSecret", Secret)
        );
        using var client = host.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }
        );
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        using var login = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { username = "admin", password = fixture.Password }),
        };
        login.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        using var session = await client.SendAsync(login);
        Assert.Equal(HttpStatusCode.NoContent, session.StatusCode);

        const string healthUrl = "/api/communications/health";
        var before = await client.GetFromJsonAsync<CommunicationsHealthDto>(healthUrl);
        var id = await CreateAsync(OutboxMessageStatus.Accepted);
        var body = Event(id, "email.bounced");
        var callback = "msg_" + Guid.NewGuid().ToString("N");
        using var posted = await PostAsync(client, body, svixId: callback);
        using var replayed = await PostAsync(client, body, svixId: callback);
        Assert.Equal(HttpStatusCode.OK, posted.StatusCode);
        Assert.Equal(HttpStatusCode.OK, replayed.StatusCode);
        Assert.Equal(OutboxMessageStatus.Failed, await StatusAsync(id));

        var after = await client.GetFromJsonAsync<CommunicationsHealthDto>(healthUrl);
        Assert.Equal(before!.FailedLast24Hours + 1, after!.FailedLast24Hours);
        Assert.Contains(after.RecentFailures, failure => failure.Reason == "resend_email_bounced");
    }

    [PostgresFact]
    public async Task Replay_is_atomic_and_a_reused_event_id_with_other_content_is_refused()
    {
        await using var host = fixture.Factory.WithWebHostBuilder(b =>
            b.UseSetting("Resend:WebhookSigningSecret", Secret)
        );
        using var client = host.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }
        );
        var id = await CreateAsync(OutboxMessageStatus.Unknown);
        var body = Event(id);
        var svixId = "msg_" + Guid.NewGuid().ToString("N");
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var signature = V1(svixId, timestamp, Bytes(body));

        var responses = await Task.WhenAll(
            Enumerable
                .Range(0, 5)
                .Select(_ =>
                    PostAsync(client, body, svixId: svixId, timestamp: timestamp, signature: signature)
                )
        );
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        foreach (var response in responses)
        {
            response.Dispose();
        }

        Assert.Equal(OutboxMessageStatus.Delivered, await StatusAsync(id));

        // Same svix-id replaying different content: signature is valid, receipt hash differs.
        var other = await CreateAsync(OutboxMessageStatus.Accepted);
        var tampered = Event(other);
        using var refused = await PostAsync(
            client,
            tampered,
            svixId: svixId,
            timestamp: timestamp,
            signature: V1(svixId, timestamp, Bytes(tampered))
        );
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal(OutboxMessageStatus.Accepted, await StatusAsync(other));

        using var forged = await PostAsync(client, Event(other), signature: V1("x", "1", Bytes("y")));
        Assert.Equal(HttpStatusCode.Unauthorized, forged.StatusCode);
    }

    [PostgresFact]
    public async Task Timestamp_window_headers_and_secret_fail_closed()
    {
        await using var host = fixture.Factory.WithWebHostBuilder(b =>
            b.UseSetting("Resend:WebhookSigningSecret", Secret)
        );
        using var client = host.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }
        );
        var id = await CreateAsync(OutboxMessageStatus.Unknown);
        var body = Event(id);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        foreach (var offset in new[] { -301L, 301L })
        {
            var ts = (now + offset).ToString(CultureInfo.InvariantCulture);
            using var stale = await PostAsync(
                client,
                body,
                timestamp: ts,
                signature: V1("msg_stale", ts, Bytes(body))
            );
            Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);
        }

        using var missing = await PostAsync(client, body, omitSignature: true);
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        using var wrongKey = await PostAsync(
            client,
            body,
            signature: V1(
                "msg_wrong",
                now.ToString(CultureInfo.InvariantCulture),
                Bytes(body),
                "other-key-padding-32-bytes!!!!!"u8.ToArray()
            )
        );
        Assert.Equal(HttpStatusCode.Unauthorized, wrongKey.StatusCode);
        Assert.Equal(OutboxMessageStatus.Unknown, await StatusAsync(id));
    }

    [PostgresFact]
    public async Task Unconfigured_secret_and_events_without_our_tag_are_safe()
    {
        await using var host = fixture.Factory.WithWebHostBuilder(_ => { });
        using var client = host.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }
        );
        using var unconfigured = await PostAsync(client, Event(Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unconfigured.StatusCode);

        await using var configured = fixture.Factory.WithWebHostBuilder(b =>
            b.UseSetting("Resend:WebhookSigningSecret", Secret)
        );
        using var signed = configured.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }
        );
        var id = await CreateAsync(OutboxMessageStatus.Accepted);
        // Another app sharing the Resend account: valid signature, no gf-message tag.
        var foreign = JsonSerializer.Serialize(
            new
            {
                type = "email.delivered",
                created_at = DateTimeOffset.UtcNow,
                data = new
                {
                    email_id = "x",
                    from = "a@b.c",
                    to = ForeignRecipients,
                },
            }
        );
        using var ignored = await PostAsync(signed, foreign);
        Assert.Equal(HttpStatusCode.OK, ignored.StatusCode);
        Assert.Equal(OutboxMessageStatus.Accepted, await StatusAsync(id));

        // Right tag but a recipient that does not match the outbox row.
        using var mismatched = await PostAsync(signed, Event(id, recipient: "other@example.invalid"));
        Assert.Equal(HttpStatusCode.OK, mismatched.StatusCode);
        Assert.Equal(OutboxMessageStatus.Accepted, await StatusAsync(id));
    }

    [PostgresFact]
    public async Task Erased_email_keeps_signed_recipient_verification_without_retaining_the_address()
    {
        await using var host = fixture.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Resend:WebhookSigningSecret", Secret);
            b.UseSetting("Communications:RecipientHashKey", "test-only-erasure-key-at-least-32-characters");
        });
        using var client = host.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }
        );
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

        using var wrongContact = await PostAsync(client, Event(id, recipient: "other@example.invalid"));
        Assert.Equal(HttpStatusCode.OK, wrongContact.StatusCode);
        Assert.Equal(OutboxMessageStatus.Unknown, await StatusAsync(id));
        using var valid = await PostAsync(client, Event(id));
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
        {
            await create.ExecuteNonQueryAsync();
        }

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
                    new Dictionary<string, string?> { ["Resend:WebhookSigningSecret"] = Secret }
                )
                .Build();
            var receiver = new ResendDeliveryReports(source, configuration, TimeProvider.System);
            var body = Event(id);
            var svixId = "msg_" + Guid.NewGuid().ToString("N");
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            Assert.Equal(
                200,
                await receiver.ReceiveAsync(
                    svixId,
                    timestamp,
                    V1(svixId, timestamp, Bytes(body)),
                    Bytes(body),
                    default
                )
            );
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

    [PostgresFact]
    public async Task Complaint_after_delivery_keeps_the_delivery_evidence()
    {
        await using var host = fixture.Factory.WithWebHostBuilder(b =>
            b.UseSetting("Resend:WebhookSigningSecret", Secret)
        );
        using var client = host.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }
        );
        var id = await CreateAsync(OutboxMessageStatus.Accepted);
        await SetDeliveredAsync(id);

        using var complaint = await PostAsync(client, Event(id, "email.complained"));
        Assert.Equal(HttpStatusCode.OK, complaint.StatusCode);

        await using var scope = host.Services.CreateAsyncScope();
        var stored = await scope
            .ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Set<OutboxMessage>()
            .AsNoTracking()
            .SingleAsync(x => x.Id == id);
        // Delivered stays Delivered with its timestamp; the complaint is recorded as the terminal error.
        Assert.Equal(OutboxMessageStatus.Delivered, stored.Status);
        Assert.NotNull(stored.DeliveredAt);
        Assert.Equal("resend_email_complained", stored.LastError);
    }

    [PostgresFact]
    public async Task Signature_covers_the_exact_bytes_so_binary_bodies_fail_after_auth()
    {
        await using var host = fixture.Factory.WithWebHostBuilder(b =>
            b.UseSetting("Resend:WebhookSigningSecret", Secret)
        );
        using var client = host.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }
        );
        var id = await CreateAsync(OutboxMessageStatus.Unknown);

        // Invalid UTF-8 signed correctly: authentication passes, JSON parsing then refuses with 400 —
        // never a 401, which would mean the signature was computed over re-encoded text.
        var garbage = new byte[] { 0xFF, 0xFE, 0x00, 0xC3, 0x28 };
        var svixId = "msg_" + Guid.NewGuid().ToString("N");
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        using var invalid = await PostAsync(
            client,
            "",
            svixId: svixId,
            timestamp: timestamp,
            signature: V1(svixId, timestamp, garbage),
            rawBody: garbage
        );
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(OutboxMessageStatus.Unknown, await StatusAsync(id));

        // A UTF-8 BOM is part of the signed payload: authentication still passes and the strict
        // JSON parser then refuses the body with 400 (never a 401 signature failure).
        var withBom = new byte[] { 0xEF, 0xBB, 0xBF }
            .Concat(Bytes(Event(id)))
            .ToArray();
        using var bom = await PostAsync(
            client,
            "",
            svixId: "msg_" + Guid.NewGuid().ToString("N"),
            rawBody: withBom
        );
        Assert.Equal(HttpStatusCode.BadRequest, bom.StatusCode);
        Assert.Equal(OutboxMessageStatus.Unknown, await StatusAsync(id));
    }

    // A dedicated organization with its own clinic and an encrypted stored Resend account, so the
    // shared fixture organization never counts as "has a stored account" for the platform tests.
    private async Task<(Guid OrganizationId, Guid ClinicId)> CreateStoredResendOrganizationAsync(
        string webhookSecret
    )
    {
        var organizationId = Guid.NewGuid();
        var clinicId = Guid.NewGuid();
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Clinics.Add(new Clinic(clinicId, "Unidade webhook"));
        db.ClinicOrganizations.Add(new ClinicOrganization(clinicId, organizationId));
        await db.SaveChangesAsync();

        var protection = scope.ServiceProvider.GetRequiredService<IntegrationSecretProtection>();
        var admin = scope.ServiceProvider.GetRequiredService<AdminDbContext>();
        var config = new ResendConnectionConfig(
            "re_stored_test",
            "no-reply@example.invalid",
            WebhookSigningSecret: webhookSecret
        );
        admin.Organizations.Add(
            new GabineteFlow.Admin.Domain.Entities.Organization(
                organizationId,
                "Organização webhook",
                null,
                null,
                DateTimeOffset.UtcNow
            )
        );
        admin.IntegrationConnections.Add(
            new GabineteFlow.Admin.Domain.Entities.IntegrationConnection(
                Guid.NewGuid(),
                organizationId,
                "Resend da organização",
                Admin.Domain.Enums.IntegrationProvider.Resend,
                protection.Protect(
                    organizationId,
                    IntegrationConfigSerializer.SerializeResend(config),
                    Admin.Domain.Enums.IntegrationProvider.Resend
                ),
                DateTimeOffset.UtcNow
            )
        );
        await admin.SaveChangesAsync();
        return (organizationId, clinicId);
    }

    [PostgresFact]
    public async Task Stored_organization_webhook_secret_authenticates_without_platform_secret()
    {
        var orgSecretBytes = "stored-org-webhook-key-32bytes!!"u8.ToArray();
        var orgSecret = "whsec_" + Convert.ToBase64String(orgSecretBytes);
        var (organizationId, clinicId) = await CreateStoredResendOrganizationAsync(orgSecret);
        var id = await CreateAsync(OutboxMessageStatus.Unknown, clinicId, organizationId);

        // No Resend:WebhookSigningSecret in configuration: only the stored secret can authenticate.
        await using var host = fixture.Factory.WithWebHostBuilder(_ => { });
        using var client = host.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }
        );
        var body = Event(id);
        var svixId = "msg_" + Guid.NewGuid().ToString("N");
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        using var signed = await PostAsync(
            client,
            body,
            svixId: svixId,
            timestamp: timestamp,
            signature: V1(svixId, timestamp, Bytes(body), orgSecretBytes)
        );
        Assert.Equal(HttpStatusCode.OK, signed.StatusCode);
        Assert.Equal(OutboxMessageStatus.Delivered, await StatusAsync(id));
    }

    [PostgresFact]
    public async Task Organization_secret_never_updates_another_organization_or_platform_scope()
    {
        var orgSecretBytes = "org-a-webhook-key-32bytes!!!!"u8.ToArray();
        var orgSecret = "whsec_" + Convert.ToBase64String(orgSecretBytes);
        var (organizationA, clinicA) = await CreateStoredResendOrganizationAsync(orgSecret);
        var messageA = await CreateAsync(OutboxMessageStatus.Unknown, clinicA, organizationA);
        var messageB = await CreateAsync(OutboxMessageStatus.Unknown); // fixture organization

        await using var host = fixture.Factory.WithWebHostBuilder(b =>
            b.UseSetting("Resend:WebhookSigningSecret", Secret)
        );
        using var client = host.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }
        );

        // Org A's stored secret signs a callback for Org B's message: the scope binds the row
        // lookup, so Org B's row is invisible and nothing changes.
        var foreignBody = Event(messageB);
        var svixId = "msg_" + Guid.NewGuid().ToString("N");
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        using var crossOrg = await PostAsync(
            client,
            foreignBody,
            svixId: svixId,
            timestamp: timestamp,
            signature: V1(svixId, timestamp, Bytes(foreignBody), orgSecretBytes)
        );
        Assert.Equal(HttpStatusCode.OK, crossOrg.StatusCode);
        Assert.Equal(OutboxMessageStatus.Unknown, await StatusAsync(messageB));

        // The platform secret must not reach rows of an organization with its own stored account.
        var ownBody = Event(messageA);
        using var platformOnStoredOrg = await PostAsync(client, ownBody);
        Assert.Equal(HttpStatusCode.OK, platformOnStoredOrg.StatusCode);
        Assert.Equal(OutboxMessageStatus.Unknown, await StatusAsync(messageA));

        // The same stored secret still authenticates its own organization's row.
        var ownSvix = "msg_" + Guid.NewGuid().ToString("N");
        var ownTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        using var own = await PostAsync(
            client,
            ownBody,
            svixId: ownSvix,
            timestamp: ownTimestamp,
            signature: V1(ownSvix, ownTimestamp, Bytes(ownBody), orgSecretBytes)
        );
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.Equal(OutboxMessageStatus.Delivered, await StatusAsync(messageA));
    }
}
