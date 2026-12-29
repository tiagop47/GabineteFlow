using System.Diagnostics;
using System.Diagnostics.Metrics;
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
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

// The communications module end to end on PostgreSQL, with delivery opened only through a test gate and
// providers replaced by local fakes: nothing reaches uSendit or Resend.
public sealed partial class CommunicationsDispatchTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>
{
    private sealed class OpenGate : IDeliveryGate
    {
        public bool SendingEnabled => true;
    }

    private static async Task<long> CountDispatchesAsync(Func<Task> process)
    {
        using var activity = new Activity("test.outbox").SetIdFormat(ActivityIdFormat.W3C).Start();
        using var listener = new MeterListener();
        long count = 0;
        listener.InstrumentPublished = (instrument, source) =>
        {
            if (
                instrument.Meter.Name == "GabineteFlow.Communications"
                && instrument.Name == "gabineteflow.communications.outbox.dispatched"
            )
            {
                source.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>(
            (_, value, _, _) =>
            {
                if (Activity.Current?.TraceId == activity.TraceId)
                {
                    Interlocked.Add(ref count, value);
                }
            }
        );
        listener.Start();
        await process();
        return count;
    }

    private sealed class FakeSms : ISmsGateway
    {
        public readonly List<SmsSubmission> Sent = [];
        public Queue<GatewayResult> Results { get; } = new();
        public GatewayResult Reconciliation { get; set; } = new(DeliveryOutcome.Unknown);
        public Action<SmsSubmission>? OnSend { get; set; }

        public Task<GatewayResult> SendAsync(SmsSubmission message, CancellationToken ct)
        {
            OnSend?.Invoke(message);
            lock (Sent)
            {
                Sent.Add(message);
            }

            return Task.FromResult(
                Results.TryDequeue(out var result)
                    ? result
                    : new GatewayResult(DeliveryOutcome.Accepted, "fake-" + message.MessageId)
            );
        }

        public Action<Guid>? OnReconcile { get; set; }

        public Task<GatewayResult> ReconcileAsync(Guid messageId, CancellationToken ct)
        {
            OnReconcile?.Invoke(messageId);
            return Task.FromResult(Reconciliation);
        }
    }

    private sealed class NoEmail : IEmailGateway
    {
        public Task<GatewayResult> SendAsync(EmailSubmission message, CancellationToken ct)
        {
            throw new InvalidOperationException("Email não faz parte deste cenário.");
        }
    }

    [PostgresFact]
    public async Task Wallet_never_overspends_and_each_message_is_charged_or_refunded_once()
    {
        var organization = await OrganizationAsync(Guid.NewGuid());
        var credits = new SmsCreditService(Ledger, TimeProvider.System);
        await credits.AdjustAsync("operador", organization, 10, "Pacote de teste", Guid.NewGuid(), default);

        var reservations = await Task.WhenAll(
            Enumerable
                .Range(0, 40)
                .Select(_ => credits.TryReserveAsync(organization, Guid.NewGuid(), 1, default))
        );
        Assert.Equal(10, reservations.Count(x => x));
        Assert.Equal(0, await credits.BalanceAsync(organization, default));

        await credits.AdjustAsync("operador", organization, 5, "Reforço", Guid.NewGuid(), default);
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

        await Assert.ThrowsAsync<Domain.Exceptions.DomainException>(() =>
            credits.AdjustAsync("operador", organization, -5, "Retirar demais", Guid.NewGuid(), default)
        );
        var ledger = await credits.LedgerAsync(organization, 500, default);
        Assert.Equal(await credits.BalanceAsync(organization, default), ledger.Sum(x => x.Amount));
    }

    [PostgresFact]
    public async Task Appointment_changes_queue_send_withdraw_and_reconcile_messages_once()
    {
        await SqlAsync("DELETE FROM communications.provider_health");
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
                services.RemoveAll<ISmsAccountSource>();
                services.RemoveAll<StoredSmsAccounts>();
                services.RemoveAll<SingleSmsAccount>();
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
        // The fixture is shared: another scenario may already have saved these settings.
        var currentSettings = await client.GetFromJsonAsync<JsonElement>("/api/communications/settings");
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
                    version = currentSettings.GetProperty("version").GetInt32(),
                }
            )
        )
        {
            Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
        }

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
        var practitioner = await FixtureStaffProvisioning.PractitionerAsync(
            fixture,
            "Profissional " + marker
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
        {
            Assert.True(allowed.IsSuccessStatusCode, await allowed.Content.ReadAsStringAsync());
        }

        var credits = new SmsCreditService(Ledger, TimeProvider.System);
        await credits.AdjustAsync("operador", organization, 20, "Créditos do teste", Guid.NewGuid(), default);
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
            Guid.NewGuid().ToString()
        );
        Assert.True(booked.StatusCode == HttpStatusCode.Created, await booked.Content.ReadAsStringAsync());
        var appointment = (await booked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(
            ["appointment.confirmation:Pending", "appointment.reminder:Pending"],
            await MessagesAsync(appointment)
        );

        // Two workers at once: the confirmation leaves exactly once; the reminder is not due yet.
        var worker = open.Services.GetRequiredService<OutboxProcessor>();
        var dispatches = await CountDispatchesAsync(() =>
            Task.WhenAll(worker.ProcessBatchAsync(default), worker.ProcessBatchAsync(default))
        );
        Assert.Equal(1, dispatches);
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
        {
            Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync());
        }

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
        {
            Assert.True(cancelled.IsSuccessStatusCode, await cancelled.Content.ReadAsStringAsync());
        }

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
            Guid.NewGuid().ToString()
        );
        Assert.Equal(HttpStatusCode.Created, other.StatusCode);
        var silent = (await other.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Empty(await MessagesAsync(silent));

        // Pending work must not use a disabled template or an expired appointment.
        await SqlAsync(
            $"UPDATE communications.outbox_messages SET \"Status\" = 6 WHERE \"AppointmentId\" = '{appointment}' AND \"Status\" = 0"
        );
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
                "inactive-template" => "modelo removido ou desativado",
                _ => "hora da consulta ultrapassada",
            };
            Assert.Contains(expected, actual.LastError);
        }
    }

    private NpgsqlDataSource? ledger;

    private sealed class BrokenCooldown : IRecipientCooldown
    {
        public Task<RecipientReservation> ReserveAsync(
            Guid organizationId,
            string channel,
            string recipient,
            string eventKey,
            string? clientId,
            CancellationToken ct
        )
        {
            throw new InvalidOperationException("Ligação à base de dados perdida (teste).");
        }

        public Task ReleaseAsync(Guid organizationId, string channel, string eventKey, CancellationToken ct)
        {
            return Task.CompletedTask;
        }
    }

    [PostgresFact]
    public async Task Unreachable_provider_is_retried_with_backoff_and_the_message_is_charged_once()
    {
        var sms = new FakeSms();
        var (factory, organization, appointment) = await BookedAsync(sms, "+351 912 000 441");
        await using var _ = factory;
        var credits = new SmsCreditService(Ledger, TimeProvider.System);
        var worker = factory.Services.GetRequiredService<OutboxProcessor>();
        var before = await credits.BalanceAsync(organization, default);

        // Nothing reached uSendit: the confirmation waits for another try instead of being lost.
        sms.Results.Enqueue(
            new GatewayResult(DeliveryOutcome.NotAttempted, ErrorCode: "usendit_unreachable")
        );
        await worker.ProcessBatchAsync(default);
        Assert.Single(sms.Sent);
        Assert.Contains("appointment.confirmation:Pending", await MessagesAsync(appointment));
        var reserved = before - await credits.BalanceAsync(organization, default);
        Assert.True(reserved > 0);

        // Not due before the backoff; once due, the next try leaves and the credits are charged only once.
        await worker.ProcessBatchAsync(default);
        Assert.Single(sms.Sent);
        await DueAsync(appointment);
        await worker.ProcessBatchAsync(default);
        Assert.Equal(2, sms.Sent.Count);
        Assert.Equal(sms.Sent[0].MessageId, sms.Sent[1].MessageId);
        Assert.Contains("appointment.confirmation:Accepted", await MessagesAsync(appointment));
        Assert.Equal(before - reserved, await credits.BalanceAsync(organization, default));
    }

    [PostgresFact]
    public async Task Provider_never_reachable_gives_up_after_max_attempts_refunds_and_stops_calling()
    {
        var sms = new FakeSms();
        var (factory, organization, appointment) = await BookedAsync(sms, "+351 912 000 442");
        await using var _ = factory;
        var credits = new SmsCreditService(Ledger, TimeProvider.System);
        var worker = factory.Services.GetRequiredService<OutboxProcessor>();
        var before = await credits.BalanceAsync(organization, default);
        for (var attempt = 0; attempt < 8; attempt++)
        {
            sms.Results.Enqueue(
                new GatewayResult(DeliveryOutcome.NotAttempted, ErrorCode: "usendit_unreachable")
            );
            await DueAsync(appointment);
            await worker.ProcessBatchAsync(default);
        }

        // Bounded: five tries (MaxAttempts), then a final failure with the credits returned. Never a loop.
        Assert.Equal(5, sms.Sent.Count);
        Assert.Contains("appointment.confirmation:Failed", await MessagesAsync(appointment));
        Assert.Equal(before, await credits.BalanceAsync(organization, default));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var messageId = sms.Sent[0].MessageId;
        Assert.False(await db.Set<SendQuotaUsage>().AnyAsync(x => x.MessageId == messageId));
    }

    [PostgresFact]
    public async Task Internal_error_before_sending_never_strands_the_message_nor_calls_the_provider()
    {
        var sms = new FakeSms();
        var (factory, organization, appointment) = await BookedAsync(
            sms,
            "+351 912 000 443",
            services =>
            {
                services.RemoveAll<IRecipientCooldown>();
                services.AddSingleton<IRecipientCooldown, BrokenCooldown>();
            }
        );
        await using var _ = factory;
        var credits = new SmsCreditService(Ledger, TimeProvider.System);
        var worker = factory.Services.GetRequiredService<OutboxProcessor>();
        var before = await credits.BalanceAsync(organization, default);

        // The batch survives the error and the message returns to the queue instead of staying in Processing.
        Assert.Equal(1, await worker.ProcessBatchAsync(default));
        Assert.Empty(sms.Sent);
        Assert.Contains("appointment.confirmation:Pending", await MessagesAsync(appointment));
        for (var attempt = 0; attempt < 6; attempt++)
        {
            await DueAsync(appointment);
            await worker.ProcessBatchAsync(default);
        }

        Assert.Empty(sms.Sent);
        Assert.Contains("appointment.confirmation:Failed", await MessagesAsync(appointment));
        Assert.Equal(before, await credits.BalanceAsync(organization, default));
    }

    private sealed class CompanyAccount(Guid organizationId) : ISmsAccountSource
    {
        public bool Enabled { get; set; } = true;
        public List<Guid> Organizations { get; } = [];

        public Task<IReadOnlyDictionary<string, string?>?> LoadAsync(Guid requested, CancellationToken ct)
        {
            Organizations.Add(requested);
            return Task.FromResult<IReadOnlyDictionary<string, string?>?>(
                !Enabled || requested != organizationId
                    ? null
                    : new Dictionary<string, string?>
                    {
                        ["USendit:Username"] = "company-subuser",
                        ["USendit:Password"] = "company-password",
                        ["USendit:Sender"] = "EMPRESA",
                        ["USendit:Endpoint"] = UsenditSmsGateway.SandboxEndpoint,
                        ["USendit:CreditsPerSegmentPortugal"] = "1",
                        ["USendit:CreditsPerSegmentInternational"] = "4",
                        ["Communications:Delivery:Mode"] = "Sandbox",
                        ["Communications:Limits:SmsCreditsPerOrganizationPerDay"] = "1000",
                        ["Communications:Limits:SmsCreditsPlatformPerDay"] = "1000",
                    }
            );
        }
    }

    [PostgresFact]
    public async Task Stored_account_dispatch_uses_company_credentials_and_sender_without_internal_wallet()
    {
        var organization = await OrganizationAsync(null);
        var account = new CompanyAccount(organization);
        var sms = new FakeSms();
        var (factory, _, appointment) = await BookedAsync(
            sms,
            "+351 912 000 551",
            services =>
            {
                services.AddSingleton<StoredSmsAccounts>();
                services.AddSingleton<ISmsAccountSource>(account);
                services.RemoveAll<IDeliveryGate>();
                services.AddSingleton<IDeliveryGate>(provider =>
                    provider.GetRequiredService<DeliveryConfiguration>()
                );
            }
        );
        await using var owned = factory;
        var root = factory.Services.GetRequiredService<IConfiguration>();
        root["USendit:Username"] = "master-must-never-be-used";
        root["USendit:Password"] = "master-password";
        root["USendit:Sender"] = "MASTER";
        var runtime = factory.Services.GetRequiredService<SmsAccountConfiguration>();
        sms.OnSend = submission =>
        {
            Assert.Equal("company-subuser", runtime["USendit:Username"]);
            Assert.Equal("company-password", runtime["USendit:Password"]);
            Assert.Equal("EMPRESA", submission.Sender);
        };
        var credits = new SmsCreditService(Ledger, TimeProvider.System);
        var balance = await credits.BalanceAsync(organization, default) ?? 0;
        await credits.AdjustAsync(
            "operador",
            organization,
            -balance,
            "Carteira interna não usada nesta conta",
            Guid.NewGuid(),
            default
        );
        Assert.Equal(0, await credits.BalanceAsync(organization, default));

        var worker = factory.Services.GetRequiredService<OutboxProcessor>();
        await worker.ProcessBatchAsync(default);
        await worker.ProcessBatchAsync(default);

        Assert.Single(sms.Sent);
        Assert.Contains("appointment.confirmation:Accepted", await MessagesAsync(appointment));
        Assert.Equal(0, await credits.BalanceAsync(organization, default));
        Assert.All(account.Organizations, requested => Assert.Equal(organization, requested));
        Assert.Equal("", runtime["USendit:Username"]);
    }

    [PostgresFact]
    public async Task Missing_stored_account_postpones_without_falling_back_to_global_credentials()
    {
        var organization = await OrganizationAsync(null);
        var account = new CompanyAccount(organization);
        var sms = new FakeSms();
        var (factory, _, appointment) = await BookedAsync(
            sms,
            "+351 912 000 552",
            services =>
            {
                services.AddSingleton<StoredSmsAccounts>();
                services.AddSingleton<ISmsAccountSource>(account);
                services.RemoveAll<IDeliveryGate>();
                services.AddSingleton<IDeliveryGate>(provider =>
                    provider.GetRequiredService<DeliveryConfiguration>()
                );
            }
        );
        await using var owned = factory;
        var root = factory.Services.GetRequiredService<IConfiguration>();
        root["USendit:Username"] = "master-must-never-be-used";
        root["USendit:Password"] = "master-password";
        root["Communications:Delivery:Mode"] = "Sandbox";
        account.Enabled = false;

        var worker = factory.Services.GetRequiredService<OutboxProcessor>();
        Assert.Equal(0, await CountDispatchesAsync(() => worker.ProcessBatchAsync(default)));

        Assert.Empty(sms.Sent);
        Assert.Contains("appointment.confirmation:Pending", await MessagesAsync(appointment));
        await using var scope = factory.Services.CreateAsyncScope();
        var message = await scope
            .ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Set<OutboxMessage>()
            .AsNoTracking()
            .SingleAsync(x => x.AppointmentId == appointment && x.MessageType == "appointment.confirmation");
        Assert.Equal(0, message.AttemptCount);
        Assert.True(message.NextAttemptAt > DateTimeOffset.UtcNow.AddMinutes(10));
    }

    private sealed class LiveSmsAccount(Guid organizationId) : ISmsAccountSource
    {
        public readonly List<Guid> Requests = [];

        public Task<IReadOnlyDictionary<string, string?>?> LoadAsync(Guid requested, CancellationToken ct)
        {
            Requests.Add(requested);
            return Task.FromResult<IReadOnlyDictionary<string, string?>?>(
                requested != organizationId
                    ? null
                    : new Dictionary<string, string?>
                    {
                        ["USendit:Username"] = "live-company",
                        ["USendit:Password"] = "live-password",
                        ["USendit:Sender"] = "EMPRESA",
                        ["USendit:Endpoint"] = DeliveryConfiguration.UsenditProductionEndpoint,
                        ["USendit:CreditsPerSegmentPortugal"] = "1",
                        ["USendit:CreditsPerSegmentInternational"] = "4",
                        ["Communications:Delivery:Mode"] = "Live",
                    }
            );
        }
    }

    private sealed class NoStoredEmail : IEmailAccountSource
    {
        public readonly List<Guid> Requests = [];

        public Task<EmailAccount?> LoadAsync(Guid organizationId, CancellationToken ct)
        {
            Requests.Add(organizationId);
            return Task.FromResult<EmailAccount?>(null);
        }
    }

    private sealed class FakeEmail : IEmailGateway
    {
        public readonly List<EmailSubmission> Sent = [];

        public Task<GatewayResult> SendAsync(EmailSubmission message, CancellationToken ct)
        {
            lock (Sent)
            {
                Sent.Add(message);
            }

            return Task.FromResult(new GatewayResult(DeliveryOutcome.Accepted, "fake-" + message.MessageId));
        }
    }

    [PostgresFact]
    public async Task Live_sms_account_never_moves_queued_email_out_of_the_global_sandbox_mode()
    {
        var organization = await OrganizationAsync(null);
        var smsAccount = new LiveSmsAccount(organization);
        var emailAccount = new NoStoredEmail();
        var email = new FakeEmail();
        var factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Communications:Delivery:Mode", "Sandbox");
            builder.UseSetting("Resend:ApiKey", "re_test_never_used");
            builder.UseSetting("Resend:FromEmail", "no-reply@example.invalid");
            builder.UseSetting(
                "Resend:WebhookSigningSecret",
                "whsec_" + Convert.ToBase64String(new byte[32])
            );
            builder.UseSetting("Communications:Limits:EmailsPerOrganizationPerDay", "100");
            builder.UseSetting("Communications:Limits:EmailsPlatformPerDay", "500");
            // Sandbox always demands the allowed-recipient list; Live unrestricted would not. With
            // no allowed email recipient the channel must stay not-ready — unless the Live mode of
            // the stored SMS account leaks into the email overlay.
            builder.UseSetting("Communications:RestrictRecipients", "false");
            builder.ConfigureTestServices(collection =>
            {
                collection.AddSingleton<StoredSmsAccounts>();
                collection.AddSingleton<ISmsAccountSource>(smsAccount);
                collection.AddSingleton<IEmailAccountSource>(emailAccount);
                collection.RemoveAll<ISmsGateway>();
                collection.AddSingleton<ISmsGateway>(new FakeSms());
                collection.RemoveAll<IEmailGateway>();
                collection.AddSingleton<IEmailGateway>(email);
                collection.RemoveAll<IDeliveryGate>();
                collection.AddSingleton<IDeliveryGate>(provider =>
                    provider.GetRequiredService<DeliveryConfiguration>()
                );
            });
        });
        await using var owned = factory;

        Guid messageId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var message = OutboxMessage.Create(
                fixture.ClinicId,
                organization,
                "email",
                "patient@example.invalid",
                null,
                "Assunto",
                "Corpo",
                Guid.NewGuid().ToString("N")
            );
            db.Set<OutboxMessage>().Add(message);
            await db.SaveChangesAsync();
            messageId = message.Id;
        }

        var worker = factory.Services.GetRequiredService<OutboxProcessor>();
        Assert.Equal(1, await worker.ProcessBatchAsync(default));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var stored = await scope
                .ServiceProvider.GetRequiredService<ApplicationDbContext>()
                .Set<OutboxMessage>()
                .AsNoTracking()
                .SingleAsync(x => x.Id == messageId);
            Assert.Equal(OutboxMessageStatus.Pending, stored.Status);
            Assert.Equal(0, stored.AttemptCount);
        }

        Assert.Empty(email.Sent);
        // Each channel resolves only its own account source.
        Assert.Empty(smsAccount.Requests);
        Assert.Equal([organization], emailAccount.Requests);
    }

    [PostgresFact]
    public async Task Single_clinic_sends_with_the_host_account_and_provider_balance_without_internal_wallet()
    {
        var sms = new FakeSms();
        var (factory, organization, appointment) = await BookedAsync(
            sms,
            "+351 912 000 553",
            services =>
            {
                services.AddSingleton<SingleSmsAccount>();
                services.RemoveAll<IDeliveryGate>();
                services.AddSingleton<IDeliveryGate>(provider =>
                    provider.GetRequiredService<DeliveryConfiguration>()
                );
            },
            new Dictionary<string, string>
            {
                ["USendit:Username"] = "clinic-account",
                ["USendit:Password"] = "clinic-password",
                ["Communications:Delivery:Mode"] = "Sandbox",
            }
        );
        await using var owned = factory;
        var runtime = factory.Services.GetRequiredService<SmsAccountConfiguration>();
        sms.OnSend = submission =>
        {
            Assert.Equal("clinic-account", runtime["USendit:Username"]);
            Assert.Equal("Gabinete", submission.Sender);
        };
        // The organization of a single clinic has no wallet in the Admin: an empty one never blocks sending.
        var credits = new SmsCreditService(Ledger, TimeProvider.System);
        var balance = await credits.BalanceAsync(organization, default) ?? 0;
        await credits.AdjustAsync(
            "operador",
            organization,
            -balance,
            "Sem carteira interna",
            Guid.NewGuid(),
            default
        );

        await factory.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default);

        Assert.Single(sms.Sent);
        Assert.Contains("appointment.confirmation:Accepted", await MessagesAsync(appointment));
        Assert.Equal(0, await credits.BalanceAsync(organization, default));
    }

    [PostgresFact]
    public async Task Reminder_claimed_before_a_reschedule_never_leaves_with_the_old_time()
    {
        var sms = new FakeSms();
        var (factory, _, appointment) = await BookedAsync(sms, "+351 912 000 444");
        await using var _ = factory;
        Guid reminder;
        DateTimeOffset startsAt;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            reminder = await db.Set<OutboxMessage>()
                .Where(x => x.AppointmentId == appointment && x.MessageType == "appointment.reminder")
                .Select(x => x.Id)
                .SingleAsync();
            startsAt = await db
                .Appointments.Where(x => x.Id == appointment)
                .Select(x => x.StartsAt)
                .SingleAsync();
        }

        // A worker has claimed the reminder (Processing), so the reschedule cannot withdraw it; it then returns
        // to the queue (as after a cooldown wait) and becomes due again.
        await SqlAsync(
            $"""UPDATE communications.outbox_messages SET "Status" = 1 WHERE "Id" = '{reminder}'"""
        );
        using (var client = await LoginAsync(factory))
        using (
            var moved = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/appointments/{appointment}/reschedule",
                new { startsAt = startsAt.AddDays(1).ToString("yyyy-MM-ddTHH:mm:ssZ"), durationMinutes = 30 },
                version: 1
            )
        )
        {
            Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync());
        }

        await SqlAsync(
            $"""UPDATE communications.outbox_messages SET "Status" = 0, "NextAttemptAt" = now() WHERE "Id" = '{reminder}'"""
        );

        var worker = factory.Services.GetRequiredService<OutboxProcessor>();
        await worker.ProcessBatchAsync(default);
        await worker.ProcessBatchAsync(default);

        Assert.DoesNotContain(sms.Sent, x => x.MessageId == reminder);
        await using var check = factory.Services.CreateAsyncScope();
        var old = await check
            .ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Set<OutboxMessage>()
            .AsNoTracking()
            .SingleAsync(x => x.Id == reminder);
        Assert.Equal(OutboxMessageStatus.Failed, old.Status);
        Assert.Contains("reagendada", old.LastError);
    }

    private sealed class SwitchGate : IDeliveryGate
    {
        public bool Open { get; set; }
        public bool SendingEnabled => Open;
    }

    [PostgresFact]
    public async Task Appointment_booked_before_the_gateway_was_ready_gets_exactly_one_reminder_once_it_is()
    {
        var gate = new SwitchGate();
        var (factory, _, appointment) = await BookedAsync(
            new FakeSms(),
            "+351 912 000 445",
            services =>
            {
                services.RemoveAll<IDeliveryGate>();
                services.AddSingleton<IDeliveryGate>(gate);
            }
        );
        await using var _ = factory;
        // Booked while nothing could be planned: no confirmation and no reminder.
        Assert.Empty(await MessagesAsync(appointment));
        var recovery = factory.Services.GetRequiredService<ReminderRecovery>();
        await recovery.RunOnceAsync(default);
        Assert.Empty(await MessagesAsync(appointment));

        // Once the channel is ready only the reminder is planned (a confirmation now would be late), once, even
        // with passes running at the same time.
        gate.Open = true;
        await Task.WhenAll(recovery.RunOnceAsync(default), recovery.RunOnceAsync(default));
        await recovery.RunOnceAsync(default);
        Assert.Equal(["appointment.reminder:Pending"], await MessagesAsync(appointment));
    }

    [PostgresFact]
    public async Task Recovery_plans_every_appointment_at_the_same_time_across_a_page_boundary_in_one_pass()
    {
        var (factory, _, booked) = await BookedAsync(new FakeSms(), "+351 912 000 450");
        await using var _ = factory;
        var startsAt = new DateTimeOffset(2041, 1, 1, 9, 0, 0, TimeSpan.Zero);
        Guid[] tied;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var template = await db.Appointments.AsNoTracking().SingleAsync(x => x.Id == booked);
            var service = await db.Services.SingleAsync(x => x.Id == template.ServiceId);
            var appointments = Enumerable
                .Range(0, 205)
                .Select(i =>
                {
                    var patient = new Patient(
                        template.OrganizationId,
                        $"Empate {i}",
                        DateTimeOffset.UtcNow,
                        phone: "+351912000450"
                    );
                    var practitioner = new Practitioner(template.ClinicId, $"Empate {i}");
                    db.AddRange(patient, practitioner);
                    return Appointment.Schedule(
                        template.ClinicId,
                        patient,
                        service,
                        practitioner,
                        startsAt,
                        null,
                        null,
                        null
                    );
                })
                .ToArray();
            db.AddRange(appointments);
            await db.SaveChangesAsync();
            tied = appointments.Select(x => x.Id).ToArray();
        }

        await factory.Services.GetRequiredService<ReminderRecovery>().RunOnceAsync(default);

        await using var verification = factory.Services.CreateAsyncScope();
        var planned = await verification
            .ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Set<OutboxMessage>()
            .AsNoTracking()
            .CountAsync(x =>
                x.AppointmentId != null
                && tied.Contains(x.AppointmentId.Value)
                && x.MessageType == AppointmentNotificationPlanner.Reminder
            );
        Assert.Equal(tied.Length, planned);
    }

    [PostgresFact]
    public async Task Recovery_never_duplicates_a_reminder_planned_at_booking()
    {
        var (factory, _, appointment) = await BookedAsync(new FakeSms(), "+351 912 000 446");
        await using var _ = factory;
        var before = await MessagesAsync(appointment);
        Assert.Contains("appointment.reminder:Pending", before);

        await factory.Services.GetRequiredService<ReminderRecovery>().RunOnceAsync(default);

        Assert.Equal(before, await MessagesAsync(appointment));
    }

    [PostgresFact]
    public async Task Patient_with_no_recorded_choice_and_a_local_mobile_gets_confirmation_and_reminder()
    {
        var sms = new FakeSms();
        var (factory, _, appointment) = await BookedAsync(
            sms,
            "912 000 447",
            settings: new Dictionary<string, string>
            {
                ["Communications:AllowedRecipients:0"] = "+351912000447",
            },
            smsChoice: null
        );
        await using var _ = factory;
        Assert.Equal(
            ["appointment.confirmation:Pending", "appointment.reminder:Pending"],
            await MessagesAsync(appointment)
        );

        await DueAsync(appointment);
        await factory.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default);

        // Still allowed at send time, and the stored "912 000 447" matches the planned international number.
        var sent = Assert.Single(sms.Sent);
        Assert.Equal("+351912000447", sent.Recipient);
        Assert.Contains("appointment.confirmation:Accepted", await MessagesAsync(appointment));
    }

    [PostgresFact]
    public async Task A_recorded_refusal_plans_nothing_and_recovery_respects_it()
    {
        var sms = new FakeSms();
        var (factory, _, appointment) = await BookedAsync(sms, "+351 912 000 448", smsChoice: false);
        await using var _ = factory;
        Assert.Empty(await MessagesAsync(appointment));

        await factory.Services.GetRequiredService<ReminderRecovery>().RunOnceAsync(default);

        Assert.Empty(await MessagesAsync(appointment));
        Assert.DoesNotContain(sms.Sent, message => message.Recipient == "+351912000448");
    }

    [PostgresFact]
    public async Task Recovery_candidates_exclude_appointments_inside_reminder_window_and_channel_refusals()
    {
        var (factory, _, booked) = await BookedAsync(new FakeSms(), "+351 912 000 451");
        await using var _ = factory;
        Guid insideWindowId;
        Guid smsRefusedOnlyId;
        Guid inactivePatientId;
        Guid anonymizedPatientId;
        Guid noPhonePatientId;
        Guid eligibleId;
        Guid clinicId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var template = await db.Appointments.AsNoTracking().SingleAsync(x => x.Id == booked);
            clinicId = template.ClinicId;
            var service = await db.Services.SingleAsync(x => x.Id == template.ServiceId);
            var now = DateTimeOffset.UtcNow;

            var pInside = new Patient(template.OrganizationId, "Dentro Janela", now, phone: "+351912000452");
            var pSmsRefused = new Patient(template.OrganizationId, "Recusa Sms", now, phone: "+351912000453");
            var pInactive = new Patient(template.OrganizationId, "Inativo", now, phone: "+351912000455");
            var pAnonymized = new Patient(template.OrganizationId, "Anonimo", now, phone: "+351912000456");
            var pNoPhone = new Patient(
                template.OrganizationId,
                "Sem Telefone",
                now,
                "sem-telefone@example.test"
            );
            var pEligible = new Patient(template.OrganizationId, "Elegivel", now, phone: "+351912000454");
            var practitioner = new Practitioner(clinicId, "Profissional Recuperacao");
            db.AddRange(pInside, pSmsRefused, pInactive, pAnonymized, pNoPhone, pEligible, practitioner);

            // Refuses SMS (the clinic's reminder channel) while keeping email allowed.
            var prefs = new CommunicationPreferences(template.OrganizationId, pSmsRefused.Id);
            prefs.Change(false, true, false, false, true, true, now, "test");
            db.Set<CommunicationPreferences>().Add(prefs);

            var insideWindow = Appointment.Schedule(
                clinicId,
                pInside,
                service,
                practitioner,
                now.AddHours(12),
                null,
                null,
                null
            );
            var smsRefusedOnly = Appointment.Schedule(
                clinicId,
                pSmsRefused,
                service,
                practitioner,
                now.AddHours(48),
                null,
                null,
                null
            );
            var inactiveAppt = Appointment.Schedule(
                clinicId,
                pInactive,
                service,
                practitioner,
                now.AddHours(49),
                null,
                null,
                null
            );
            var anonymizedAppt = Appointment.Schedule(
                clinicId,
                pAnonymized,
                service,
                practitioner,
                now.AddHours(50),
                null,
                null,
                null
            );
            var noPhoneAppt = Appointment.Schedule(
                clinicId,
                pNoPhone,
                service,
                practitioner,
                now.AddHours(51),
                null,
                null,
                null
            );
            var eligible = Appointment.Schedule(
                clinicId,
                pEligible,
                service,
                practitioner,
                now.AddHours(52),
                null,
                null,
                null
            );
            db.AddRange(insideWindow, smsRefusedOnly, inactiveAppt, anonymizedAppt, noPhoneAppt, eligible);
            pInactive.Deactivate();
            pAnonymized.Anonymize("Utente removido");
            await db.SaveChangesAsync();

            insideWindowId = insideWindow.Id;
            smsRefusedOnlyId = smsRefusedOnly.Id;
            inactivePatientId = inactiveAppt.Id;
            anonymizedPatientId = anonymizedAppt.Id;
            noPhonePatientId = noPhoneAppt.Id;
            eligibleId = eligible.Id;
        }

        var recovery = factory.Services.GetRequiredService<ReminderRecovery>();
        var candidates = await recovery.CandidateIdsAsync(default);

        Assert.Contains(eligibleId, candidates);
        Assert.DoesNotContain(insideWindowId, candidates);
        Assert.DoesNotContain(smsRefusedOnlyId, candidates);
        Assert.DoesNotContain(inactivePatientId, candidates);
        Assert.DoesNotContain(anonymizedPatientId, candidates);
        Assert.DoesNotContain(noPhonePatientId, candidates);

        // Disabling SMS on the clinic must also make FindActiveReminderChannelAsync return null.
        await using (var disableScope = factory.Services.CreateAsyncScope())
        {
            var db = disableScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Set<CommunicationSettings>()
                .Where(x => x.ClinicId == clinicId)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.SmsEnabled, false));
            Assert.Null(await ReminderRecovery.FindActiveReminderChannelAsync(db, clinicId, default));
        }
    }

    [PostgresFact]
    public async Task A_refusal_recorded_after_booking_stops_the_pending_message_at_send_time()
    {
        var sms = new FakeSms();
        var (factory, _, appointment) = await BookedAsync(sms, "+351 912 000 449", smsChoice: null);
        await using var _ = factory;
        using var client = await LoginAsync(factory);
        var appointmentView = await client.GetFromJsonAsync<JsonElement>($"/api/appointments/{appointment}");
        var patient = appointmentView.GetProperty("appointment").GetProperty("patientId").GetGuid();
        using (
            var refused = await SendAsync(
                client,
                HttpMethod.Put,
                $"/api/patients/{patient}/communication-preferences",
                new
                {
                    transactionalSmsAllowed = false,
                    transactionalEmailAllowed = true,
                    promotionalSmsConsent = false,
                    promotionalEmailConsent = false,
                    version = 1,
                }
            )
        )
        {
            Assert.True(refused.IsSuccessStatusCode, await refused.Content.ReadAsStringAsync());
        }

        await DueAsync(appointment);
        await factory.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default);

        Assert.DoesNotContain(sms.Sent, message => message.Recipient == "+351912000449");
        Assert.Contains("appointment.confirmation:Failed", await MessagesAsync(appointment));
    }

    [PostgresFact]
    public async Task New_patient_shows_notices_on_and_a_first_refusal_is_audited_as_a_revocation()
    {
        using var client = fixture.Client();
        await LoginAsync(client);
        var patient = await CreatedAsync(
            await SendAsync(
                client,
                HttpMethod.Post,
                "/api/patients",
                new { name = "Paciente " + Guid.NewGuid().ToString("N")[..6], phone = "912000450" }
            )
        );
        var view = await client.GetFromJsonAsync<JsonElement>(
            $"/api/patients/{patient}/communication-preferences"
        );
        Assert.True(view.GetProperty("transactionalSmsAllowed").GetBoolean());
        Assert.True(view.GetProperty("transactionalEmailAllowed").GetBoolean());
        Assert.False(view.GetProperty("promotionalSmsConsent").GetBoolean());
        Assert.False(view.GetProperty("promotionalEmailConsent").GetBoolean());

        using (
            var refused = await SendAsync(
                client,
                HttpMethod.Put,
                $"/api/patients/{patient}/communication-preferences",
                new
                {
                    transactionalSmsAllowed = false,
                    transactionalEmailAllowed = true,
                    promotionalSmsConsent = false,
                    promotionalEmailConsent = false,
                    version = view.GetProperty("version").GetInt32(),
                }
            )
        )
        {
            Assert.True(refused.IsSuccessStatusCode, await refused.Content.ReadAsStringAsync());
        }

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var actions = await scope
            .ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .AuditEntries.AsNoTracking()
            .Where(x => x.ResourceId == patient)
            .Select(x => x.Action)
            .ToListAsync();
        Assert.Contains("Patient.TransactionalSmsAllowed.Revoked", actions);
        Assert.DoesNotContain("Patient.TransactionalEmailAllowed.Granted", actions);
    }

    [PostgresFact]
    public async Task A_changed_number_receives_the_pending_messages_once_and_the_former_one_nothing()
    {
        var sms = new FakeSms();
        var (factory, organization, appointment) = await BookedAsync(
            sms,
            "+351 912 000 453",
            settings: new Dictionary<string, string>
            {
                ["Communications:AllowedRecipients:1"] = "+351912000454",
            }
        );
        await using var _ = factory;
        await ChangePhoneAsync(factory, appointment, "912 000 454");
        var worker = factory.Services.GetRequiredService<OutboxProcessor>();

        await DueAsync(appointment);
        await worker.ProcessBatchAsync(default);
        await worker.ProcessBatchAsync(default);

        Assert.Equal("+351912000454", Assert.Single(sms.Sent).Recipient);
        Assert.Contains("appointment.confirmation:Accepted", await MessagesAsync(appointment));

        // The reminder planned with the former number goes to the new one as well.
        await SqlAsync(
            $"""
            UPDATE communications.communication_reservations SET "ReservedAt" = "ReservedAt" - interval '2 minutes',
                "BlockedUntil" = "BlockedUntil" - interval '2 minutes' WHERE "OrganizationId" = '{organization}';
            UPDATE communications.outbox_messages SET "NextAttemptAt" = now() - interval '1 minute'
            WHERE "AppointmentId" = '{appointment}' AND "MessageType" = 'appointment.reminder';
            """
        );
        await worker.ProcessBatchAsync(default);

        Assert.Equal(2, sms.Sent.Count);
        Assert.All(sms.Sent, message => Assert.Equal("+351912000454", message.Recipient));
        await using var scope = factory.Services.CreateAsyncScope();
        var stored = await scope
            .ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Set<OutboxMessage>()
            .AsNoTracking()
            .Where(x => x.AppointmentId == appointment)
            .Select(x => x.Recipient)
            .ToListAsync();
        Assert.All(stored, recipient => Assert.Equal("+351912000454", recipient));
    }

    [PostgresFact]
    public async Task A_changed_number_outside_the_allowed_list_is_not_sent_and_nor_is_the_former_one()
    {
        var sms = new FakeSms();
        var (factory, _, appointment) = await BookedAsync(sms, "+351 912 000 455");
        await using var _ = factory;
        await ChangePhoneAsync(factory, appointment, "+351 912 000 456");

        await DueAsync(appointment);
        await factory.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default);

        Assert.Empty(sms.Sent);
        Assert.Contains("appointment.confirmation:Failed", await MessagesAsync(appointment));
    }

    [PostgresFact]
    public async Task A_removed_number_leaves_the_message_unsent()
    {
        var sms = new FakeSms();
        var (factory, _, appointment) = await BookedAsync(sms, "+351 912 000 457");
        await using var _ = factory;
        await ChangePhoneAsync(factory, appointment, null);

        await DueAsync(appointment);
        await factory.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default);

        Assert.Empty(sms.Sent);
        Assert.Contains("appointment.confirmation:Failed", await MessagesAsync(appointment));
    }

    private async Task ChangePhoneAsync(
        WebApplicationFactory<Program> factory,
        Guid appointment,
        string? phone
    )
    {
        using var client = await LoginAsync(factory);
        var details = await client.GetFromJsonAsync<JsonElement>($"/api/appointments/{appointment}");
        var patient = details.GetProperty("appointment").GetProperty("patientId").GetGuid();
        var current = await client.GetFromJsonAsync<JsonElement>($"/api/patients/{patient}");
        using var updated = await SendAsync(
            client,
            HttpMethod.Put,
            $"/api/patients/{patient}",
            new
            {
                name = current.GetProperty("name").GetString(),
                email = (string?)null,
                phone,
                taxNumber = (string?)null,
                version = current.GetProperty("version").GetInt32(),
            }
        );
        Assert.True(updated.IsSuccessStatusCode, await updated.Content.ReadAsStringAsync());
    }

    [PostgresFact]
    public async Task One_failing_reconciliation_does_not_hold_back_the_others()
    {
        var sms = new FakeSms();
        var (factory, organization, _) = await BookedAsync(sms, "+351 912 000 451");
        await using var _ = factory;
        var failing = await UnknownMessageAsync(factory, organization, "2000-01-01");
        var healthy = await UnknownMessageAsync(factory, organization, "2000-01-02");
        sms.OnReconcile = id =>
        {
            if (id == failing)
            {
                throw new InvalidOperationException("Falha simulada.");
            }
        };
        sms.Reconciliation = new GatewayResult(DeliveryOutcome.Accepted, "event:1");

        await factory.Services.GetRequiredService<OutboxProcessor>().ReconcileAsync(default);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var failed = await db.Set<OutboxMessage>().AsNoTracking().SingleAsync(x => x.Id == failing);
        // Never resent, and no longer first in the queue.
        Assert.Equal(OutboxMessageStatus.Unknown, failed.Status);
        Assert.True(failed.NextAttemptAt > DateTimeOffset.UtcNow.AddHours(-1));
        Assert.DoesNotContain(sms.Sent, message => message.MessageId == failing);
        var other = await db.Set<OutboxMessage>().AsNoTracking().SingleAsync(x => x.Id == healthy);
        Assert.Equal(OutboxMessageStatus.Accepted, other.Status);
    }

    private async Task<Guid> UnknownMessageAsync(
        WebApplicationFactory<Program> factory,
        Guid organization,
        string nextAttempt
    )
    {
        var message = OutboxMessage.Create(
            fixture.ClinicId,
            organization,
            "sms",
            "+351912000452",
            null,
            null,
            "Consulta de teste",
            "reconcile-" + Guid.NewGuid(),
            AppointmentNotificationPlanner.Reminder
        );
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Add(message);
            await db.SaveChangesAsync();
        }

        await SqlAsync(
            $"UPDATE communications.outbox_messages SET \"Status\" = {(int)OutboxMessageStatus.Unknown}, \"NextAttemptAt\" = '{nextAttempt}' WHERE \"Id\" = '{message.Id}'"
        );
        return message.Id;
    }

    private Task DueAsync(Guid appointment)
    {
        return SqlAsync(
            $"""
            UPDATE communications.outbox_messages SET "NextAttemptAt" = now() - interval '1 minute'
            WHERE "AppointmentId" = '{appointment}' AND "MessageType" = 'appointment.confirmation' AND "Status" = 0
            """
        );
    }

    /// <summary>An SMS-ready clinic, a patient with this phone (the only allowed recipient), credits and one booked
    /// appointment whose confirmation is due now. Providers are the given fakes. smsChoice is what is recorded on
    /// the patient before booking; null records nothing.</summary>
    private async Task<(
        WebApplicationFactory<Program> Factory,
        Guid Organization,
        Guid Appointment
    )> BookedAsync(
        FakeSms sms,
        string phone,
        Action<IServiceCollection>? services = null,
        IReadOnlyDictionary<string, string>? settings = null,
        bool? smsChoice = true,
        DateTimeOffset? startsAt = null,
        bool onlyReminders = false
    )
    {
        // Independent scenarios must not inherit an open circuit from another test's deliberate provider failures.
        await SqlAsync("DELETE FROM communications.provider_health");
        var organization = await OrganizationAsync(null);
        var factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting(
                "Communications:RecipientHashKey",
                "test-only-stable-hmac-key-at-least-32-characters"
            );
            builder.UseSetting("Communications:AllowedRecipients:0", phone);
            builder.UseSetting("USendit:CreditsPerSegmentPortugal", "1");
            builder.UseSetting("USendit:CreditsPerSegmentInternational", "4");
            builder.UseSetting("Communications:Limits:SmsCreditsPerOrganizationPerDay", "1000");
            builder.UseSetting("Communications:Limits:SmsCreditsPlatformPerDay", "1000");
            foreach (var (key, value) in settings ?? new Dictionary<string, string>())
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureTestServices(collection =>
            {
                collection.RemoveAll<ISmsAccountSource>();
                collection.RemoveAll<StoredSmsAccounts>();
                collection.RemoveAll<SingleSmsAccount>();
                collection.RemoveAll<IDeliveryGate>();
                collection.AddSingleton<IDeliveryGate, OpenGate>();
                collection.RemoveAll<ISmsGateway>();
                collection.AddSingleton<ISmsGateway>(sms);
                collection.RemoveAll<IEmailGateway>();
                collection.AddSingleton<IEmailGateway, NoEmail>();
                services?.Invoke(collection);
            });
        });
        using var client = await LoginAsync(factory);
        var marker = Guid.NewGuid().ToString("N")[..6];
        var template = await CreatedAsync(
            await SendAsync(
                client,
                HttpMethod.Post,
                "/api/communications/templates",
                new
                {
                    name = "Fiabilidade " + marker,
                    channel = "sms",
                    body = "Consulta {{data_consulta}} {{hora_consulta}} - {{nome_gabinete}}",
                    active = true,
                }
            )
        );
        var current = await client.GetFromJsonAsync<JsonElement>("/api/communications/settings");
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
                    confirmationTemplateId = onlyReminders ? (Guid?)null : template,
                    reminderTemplateId = template,
                    reminderHoursBefore = 24,
                    rescheduleTemplateId = onlyReminders ? (Guid?)null : template,
                    cancellationTemplateId = onlyReminders ? (Guid?)null : template,
                    version = current.TryGetProperty("version", out var version) ? version.GetInt32() : 0,
                }
            )
        )
        {
            Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
        }

        var service = await CreatedAsync(
            await SendAsync(
                client,
                HttpMethod.Post,
                "/api/services",
                new
                {
                    name = "Serviço " + marker,
                    durationMinutes = 30,
                    price = 20,
                }
            )
        );
        var practitioner = await FixtureStaffProvisioning.PractitionerAsync(
            fixture,
            "Profissional " + marker
        );
        var patient = await CreatedAsync(
            await SendAsync(
                client,
                HttpMethod.Post,
                "/api/patients",
                new { name = "Paciente " + marker, phone }
            )
        );
        if (smsChoice is { } choice)
        {
            var preferences = await client.GetFromJsonAsync<JsonElement>(
                $"/api/patients/{patient}/communication-preferences"
            );
            using var recorded = await SendAsync(
                client,
                HttpMethod.Put,
                $"/api/patients/{patient}/communication-preferences",
                new
                {
                    transactionalSmsAllowed = choice,
                    transactionalEmailAllowed = false,
                    promotionalSmsConsent = false,
                    promotionalEmailConsent = false,
                    version = preferences.GetProperty("version").GetInt32(),
                }
            );
            Assert.True(recorded.IsSuccessStatusCode, await recorded.Content.ReadAsStringAsync());
        }

        await new SmsCreditService(Ledger, TimeProvider.System).AdjustAsync(
            "operador",
            organization,
            20,
            "Créditos do teste",
            Guid.NewGuid(),
            default
        );
        // A distinct far-future slot per scenario: the shared practitioner-free clinic never conflicts.
        var start =
            startsAt
            ?? new DateTimeOffset(2033, 1, 1, 9, 0, 0, TimeSpan.Zero).AddDays(Random.Shared.Next(0, 3000));
        using var booked = await SendAsync(
            client,
            HttpMethod.Post,
            "/api/appointments",
            new
            {
                patientId = patient,
                serviceId = service,
                practitionerId = practitioner,
                startsAt = start.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            },
            Guid.NewGuid().ToString()
        );
        Assert.True(booked.StatusCode == HttpStatusCode.Created, await booked.Content.ReadAsStringAsync());
        var appointment = (await booked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        return (factory, organization, appointment);
    }

    private NpgsqlDataSource Ledger => ledger ??= NpgsqlDataSource.Create(fixture.Connection);

    private DbContextOptions<AdminDbContext> AdminOptions()
    {
        return new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options;
    }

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
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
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
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        if (version is not null)
        {
            request.Headers.Add("If-Match", $"\"{version}\"");
        }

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
