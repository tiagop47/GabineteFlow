using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace GabineteFlow.Application.Tests.Integracao;

// The communications module end to end on PostgreSQL, with delivery opened only through a test gate and
// providers replaced by local fakes: nothing reaches uSendit or Mailgun.
public sealed class CommunicationsDispatchTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private sealed class OpenGate : IDeliveryGate
    {
        public bool SendingEnabled => true;
    }

    private sealed class FakeSms : ISmsGateway
    {
        public readonly List<SmsSubmission> Sent = [];
        public Queue<GatewayResult> Results { get; } = new();
        public GatewayResult Reconciliation { get; set; } = new(DeliveryOutcome.Unknown);

        public Task<GatewayResult> SendAsync(SmsSubmission message, CancellationToken ct)
        {
            lock (Sent)
                Sent.Add(message);
            return Task.FromResult(
                Results.TryDequeue(out var result)
                    ? result
                    : new GatewayResult(DeliveryOutcome.Accepted, "fake-" + message.MessageId)
            );
        }

        public Task<GatewayResult> ReconcileAsync(Guid messageId, CancellationToken ct) =>
            Task.FromResult(Reconciliation);
    }

    private sealed class NoEmail : IEmailGateway
    {
        public Task<GatewayResult> SendAsync(EmailSubmission message, CancellationToken ct) =>
            throw new InvalidOperationException("Email não faz parte deste cenário.");
    }

    [PostgresFact]
    public async Task Wallet_never_overspends_and_each_message_is_charged_or_refunded_once()
    {
        var organization = await OrganizationAsync(Guid.NewGuid());
        var credits = new SmsCreditService(Ledger, TimeProvider.System);
        await credits.AdjustAsync("operador", organization, 10, "Pacote de teste", default);

        var reservations = await Task.WhenAll(
            Enumerable
                .Range(0, 40)
                .Select(_ => credits.TryReserveAsync(organization, Guid.NewGuid(), 1, default))
        );
        Assert.Equal(10, reservations.Count(x => x));
        Assert.Equal(0, await credits.BalanceAsync(organization, default));

        await credits.AdjustAsync("operador", organization, 5, "Reforço", default);
        var message = Guid.NewGuid();
        var same = await Task.WhenAll(
            Enumerable.Range(0, 8).Select(_ => credits.TryReserveAsync(organization, message, 2, default))
        );
        Assert.All(same, Assert.True);
        Assert.Equal(3, await credits.BalanceAsync(organization, default));
        await Task.WhenAll(
            Enumerable
                .Range(0, 5)
                .Select(_ => credits.RefundAsync(organization, message, "não enviado", default))
        );
        Assert.Equal(5, await credits.BalanceAsync(organization, default));
        // A returned reservation is never reused: the message would leave without being charged.
        Assert.False(await credits.TryReserveAsync(organization, message, 2, default));
        Assert.Equal(5, await credits.BalanceAsync(organization, default));

        var settled = Guid.NewGuid();
        Assert.True(await credits.TryReserveAsync(organization, settled, 4, default));
        await credits.SettleAsync(organization, settled, 1, default);
        await credits.SettleAsync(organization, settled, 1, default);
        Assert.Equal(4, await credits.BalanceAsync(organization, default));

        await Assert.ThrowsAsync<GabineteFlow.Domain.Exceptions.DomainException>(() =>
            credits.AdjustAsync("operador", organization, -5, "Retirar demais", default)
        );
        var ledger = await credits.LedgerAsync(organization, 500, default);
        Assert.Equal(await credits.BalanceAsync(organization, default), ledger.Sum(x => x.Amount));
    }

    [PostgresFact]
    public async Task Appointment_changes_queue_send_withdraw_and_reconcile_messages_once()
    {
        var organization = await OrganizationAsync(null);
        var sms = new FakeSms();
        await using var open = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting(
                "Communications:RecipientHashKey",
                "test-only-stable-hmac-key-at-least-32-characters"
            );
            // Restricted to listed recipients by default; this scenario's patient is the listed one.
            builder.UseSetting("Communications:AllowedRecipients:0", "00351 912 000 333");
            // SMS only leaves with the account's price confirmed.
            builder.UseSetting("USendit:CreditsPerSegmentPortugal", "1");
            builder.UseSetting("USendit:CreditsPerSegmentInternational", "4");
            builder.UseSetting("Communications:Limits:SmsCreditsPerOrganizationPerDay", "100");
            builder.UseSetting("Communications:Limits:SmsCreditsPlatformPerDay", "100");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IDeliveryGate>();
                services.AddSingleton<IDeliveryGate, OpenGate>();
                services.RemoveAll<ISmsGateway>();
                services.AddSingleton<ISmsGateway>(sms);
                services.RemoveAll<IEmailGateway>();
                services.AddSingleton<IEmailGateway, NoEmail>();
            });
        });
        using var client = await LoginAsync(open);
        var marker = Guid.NewGuid().ToString("N")[..6];
        var template = await CreatedAsync(
            await SendAsync(
                client,
                HttpMethod.Post,
                "/api/communications/templates",
                new
                {
                    name = "Consulta " + marker,
                    channel = "sms",
                    body = "Consulta {{data_consulta}} {{hora_consulta}} - {{nome_gabinete}}",
                    active = true,
                }
            )
        );
        using (
            var saved = await SendAsync(
                client,
                HttpMethod.Put,
                "/api/communications/settings",
                new
                {
                    smsEnabled = true,
                    emailEnabled = false,
                    smsSender = "Gabinete",
                    confirmationTemplateId = template,
                    reminderTemplateId = template,
                    reminderHoursBefore = 24,
                    rescheduleTemplateId = template,
                    cancellationTemplateId = template,
                    version = 0,
                }
            )
        )
            Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());

        var service = await CreatedAsync(
            await SendAsync(
                client,
                HttpMethod.Post,
                "/api/services",
                new
                {
                    name = "Avaliação " + marker,
                    durationMinutes = 30,
                    price = 20,
                }
            )
        );
        var practitioner = await CreatedAsync(
            await SendAsync(
                client,
                HttpMethod.Post,
                "/api/practitioners",
                new { name = "Profissional " + marker }
            )
        );
        var patient = await CreatedAsync(
            await SendAsync(
                client,
                HttpMethod.Post,
                "/api/patients",
                new { name = "Paciente " + marker, phone = "+351 912 000 333" }
            )
        );
        var preferences = await client.GetFromJsonAsync<JsonElement>(
            $"/api/patients/{patient}/communication-preferences"
        );
        using (
            var allowed = await SendAsync(
                client,
                HttpMethod.Put,
                $"/api/patients/{patient}/communication-preferences",
                new
                {
                    transactionalSmsAllowed = true,
                    transactionalEmailAllowed = false,
                    promotionalSmsConsent = false,
                    promotionalEmailConsent = false,
                    version = preferences.GetProperty("version").GetInt32(),
                }
            )
        )
            Assert.True(allowed.IsSuccessStatusCode, await allowed.Content.ReadAsStringAsync());

        var credits = new SmsCreditService(Ledger, TimeProvider.System);
        await credits.AdjustAsync("operador", organization, 20, "Créditos do teste", default);
        var balance = await credits.BalanceAsync(organization, default);

        using var booked = await SendAsync(
            client,
            HttpMethod.Post,
            "/api/appointments",
            new
            {
                patientId = patient,
                serviceId = service,
                practitionerId = practitioner,
                startsAt = "2031-07-01T09:00:00Z",
            },
            key: Guid.NewGuid().ToString()
        );
        Assert.True(booked.StatusCode == HttpStatusCode.Created, await booked.Content.ReadAsStringAsync());
        var appointment = (await booked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(
            ["appointment.confirmation:Pending", "appointment.reminder:Pending"],
            await MessagesAsync(appointment)
        );

        // Two workers at once: the confirmation leaves exactly once; the reminder is not due yet.
        var worker = open.Services.GetRequiredService<OutboxProcessor>();
        await Task.WhenAll(worker.ProcessBatchAsync(default), worker.ProcessBatchAsync(default));
        Assert.Single(sms.Sent);
        Assert.Equal("Gabinete", sms.Sent[0].Sender);
        Assert.Equal("+351912000333", sms.Sent[0].Recipient);
        Assert.Equal(
            ["appointment.confirmation:Accepted", "appointment.reminder:Pending"],
            await MessagesAsync(appointment)
        );
        var charged = balance - await credits.BalanceAsync(organization, default);
        Assert.True(charged > 0);

        // Moving it withdraws the reminder of the old time; the provider answer for the notice is ambiguous.
        sms.Results.Enqueue(new GatewayResult(DeliveryOutcome.Unknown, ErrorCode: "usendit_timeout"));
        using (
            var moved = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/appointments/{appointment}/reschedule",
                new { startsAt = "2031-07-02T09:00:00Z", durationMinutes = 30 },
                version: 1
            )
        )
            Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync());
        Assert.Equal(
            [
                "appointment.confirmation:Accepted",
                "appointment.reminder:Cancelled",
                "appointment.reminder:Pending",
                "appointment.reschedule:Pending",
            ],
            await MessagesAsync(appointment)
        );
        // Seconds after the confirmation the recipient interval blocks it: nothing leaves, it waits.
        await worker.ProcessBatchAsync(default);
        Assert.Single(sms.Sent);
        Assert.Contains("appointment.reschedule:Pending", await MessagesAsync(appointment));
        await SqlAsync(
            $"""
            UPDATE communications.communication_reservations SET "ReservedAt" = "ReservedAt" - interval '2 minutes',
                "BlockedUntil" = "BlockedUntil" - interval '2 minutes' WHERE "OrganizationId" = '{organization}';
            UPDATE communications.outbox_messages SET "NextAttemptAt" = now() WHERE "AppointmentId" = '{appointment}' AND "MessageType" = 'appointment.reschedule';
            """
        );
        await worker.ProcessBatchAsync(default);
        Assert.Contains("appointment.reschedule:Unknown", await MessagesAsync(appointment));
        Assert.Equal(2, sms.Sent.Count);
        var beforeReconciliation = await credits.BalanceAsync(organization, default);

        // Unknown is never resent; only a provider answer that it was not scheduled returns the credits
        // (an empty search stays unknown, see the gateway tests).
        await worker.ProcessBatchAsync(default);
        Assert.Equal(2, sms.Sent.Count);
        await SqlAsync(
            $"UPDATE communications.outbox_messages SET \"NextAttemptAt\" = now() - interval '10 minutes' WHERE \"AppointmentId\" = '{appointment}' AND \"Status\" = 5"
        );
        sms.Reconciliation = new GatewayResult(DeliveryOutcome.Rejected, ErrorCode: "usendit_not_scheduled");
        Assert.Equal(1, await worker.ReconcileAsync(default));
        Assert.Contains("appointment.reschedule:Failed", await MessagesAsync(appointment));
        Assert.True(await credits.BalanceAsync(organization, default) > beforeReconciliation);

        // Cancelling withdraws the new reminder and notifies the cancellation.
        using (
            var cancelled = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/appointments/{appointment}/cancel",
                null,
                version: 2
            )
        )
            Assert.True(cancelled.IsSuccessStatusCode, await cancelled.Content.ReadAsStringAsync());
        var final = await MessagesAsync(appointment);
        Assert.DoesNotContain("appointment.reminder:Pending", final);
        Assert.Contains("appointment.cancellation:Pending", final);

        // With the real (closed) gate the same booking queues nothing.
        using var closed = fixture.Client();
        await LoginAsync(closed);
        using var other = await SendAsync(
            closed,
            HttpMethod.Post,
            "/api/appointments",
            new
            {
                patientId = patient,
                serviceId = service,
                practitionerId = practitioner,
                startsAt = "2031-07-03T09:00:00Z",
            },
            key: Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, other.StatusCode);
        var silent = (await other.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Empty(await MessagesAsync(silent));

        // Pending work must not use a former contact, disabled template or an expired appointment.
        await SqlAsync(
            $"UPDATE communications.outbox_messages SET \"Status\" = 6 WHERE \"AppointmentId\" = '{appointment}' AND \"Status\" = 0"
        );
        await DeniedQueuedAsync("outdated-contact", "+351912000999", template);
        Guid inactive;
        await using (var scope = open.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var model = new MessageTemplate(
                fixture.ClinicId,
                "Inativo",
                "sms",
                null,
                "Consulta",
                DateTimeOffset.UtcNow
            );
            model.SetActive(false);
            db.Add(model);
            await db.SaveChangesAsync();
            inactive = model.Id;
        }
        await DeniedQueuedAsync("inactive-template", "+351912000333", inactive);
        await SqlAsync(
            $"UPDATE \"Appointments\" SET \"StartsAt\" = now() - interval '2 hours', \"EndsAt\" = now() - interval '90 minutes' WHERE \"Id\" = '{silent}'"
        );
        await DeniedQueuedAsync("expired-appointment", "+351912000333", template);
        Assert.Equal(2, sms.Sent.Count);

        async Task DeniedQueuedAsync(string marker, string recipient, Guid model)
        {
            var pending = OutboxMessage.Create(
                fixture.ClinicId,
                organization,
                "sms",
                recipient,
                null,
                null,
                "Consulta de teste",
                marker + Guid.NewGuid(),
                AppointmentNotificationPlanner.Reminder,
                appointmentId: silent,
                templateId: model
            );
            await using (var scope = open.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                db.Add(pending);
                await db.SaveChangesAsync();
            }
            await worker.ProcessBatchAsync(default);
            await using var check = open.Services.CreateAsyncScope();
            var actual = await check
                .ServiceProvider.GetRequiredService<ApplicationDbContext>()
                .Set<OutboxMessage>()
                .SingleAsync(x => x.Id == pending.Id);
            Assert.Equal(OutboxMessageStatus.Failed, actual.Status);
            var expected = marker switch
            {
                "outdated-contact" => "contacto do paciente alterado",
                "inactive-template" => "modelo removido ou desativado",
                _ => "hora da consulta ultrapassada",
            };
            Assert.Contains(expected, actual.LastError);
        }
    }

    private NpgsqlDataSource? ledger;
    private NpgsqlDataSource Ledger => ledger ??= NpgsqlDataSource.Create(fixture.Connection);

    private DbContextOptions<AdminDbContext> AdminOptions() =>
        new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options;

    // The admin schema lives in the same database; the wallet needs the organization row there.
    private async Task<Guid> OrganizationAsync(Guid? id)
    {
        var organization = id ?? Guid.Empty;
        if (id is null)
        {
            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            organization = await db
                .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
                .Select(x => x.OrganizationId)
                .SingleAsync();
        }
        await using var admin = new AdminDbContext(AdminOptions());
        await admin.Database.MigrateAsync();
        if (!await admin.Organizations.AnyAsync(x => x.Id == organization))
        {
            admin.Organizations.Add(
                new Organization(organization, "Organização de teste", null, null, DateTimeOffset.UtcNow)
            );
            await admin.SaveChangesAsync();
        }
        return organization;
    }

    private async Task<IReadOnlyList<string>> MessagesAsync(Guid appointment)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return (
            await db.Set<OutboxMessage>()
                .AsNoTracking()
                .Where(x => x.AppointmentId == appointment)
                .Select(x => new { x.MessageType, x.Status })
                .ToListAsync()
        )
            .Select(x => $"{x.MessageType}:{x.Status}")
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private async Task SqlAsync(string sql)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        await scope
            .ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Database.ExecuteSqlRawAsync(sql);
    }

    private async Task<HttpClient> LoginAsync(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient(
            new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false }
        );
        await LoginAsync(client);
        return client;
    }

    private async Task LoginAsync(HttpClient client)
    {
        using var login = await SendAsync(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = "admin", password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string url,
        object? body,
        string? key = null,
        int? version = null
    )
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        var request = new HttpRequestMessage(method, url)
        {
            Content = body is null ? null : JsonContent.Create(body),
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        if (version is not null)
            request.Headers.Add("If-Match", $"\"{version}\"");
        return await client.SendAsync(request);
    }

    private static async Task<Guid> CreatedAsync(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.True(
                response.StatusCode == HttpStatusCode.Created,
                await response.Content.ReadAsStringAsync()
            );
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }
    }
}
