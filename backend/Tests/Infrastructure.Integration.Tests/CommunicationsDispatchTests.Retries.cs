using System.Data.Common;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class CommunicationsDispatchTests
{
    public sealed partial class RetryTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
    {
        // Keep fake-clock scenarios isolated from the real-clock dispatch cases.
        private readonly CommunicationsDispatchTests bookings = new(fixture);
        private static int retryScenario;

        private sealed class RetryClock : TimeProvider
        {
            public DateTimeOffset Now { get; set; } =
                new DateTimeOffset(2032, 2, 1, 10, 0, 0, TimeSpan.Zero).AddDays(
                    -4 * Interlocked.Increment(ref retryScenario)
                );

            public override DateTimeOffset GetUtcNow() => Now;
        }

        [PostgresFact]
        public async Task Mandatory_retry_survives_a_long_outage_and_two_restarted_workers_send_once()
        {
            var (factory, sms, clock, organizationId, reminder) = await ReminderDueAsync("+351912000481");
            await using var _ = factory;
            var credits = new SmsCreditService(bookings.Ledger, clock);
            var before = await credits.BalanceAsync(organizationId, default);
            var originalWorker = factory.Services.GetRequiredService<OutboxProcessor>();
            var firstAttemptAt = clock.Now;
            string[] failures =
            [
                "usendit_http_401",
                "usendit_http_403",
                "usendit_http_429",
                "usendit_unreachable",
                "usendit_unreachable",
                "usendit_unreachable",
            ];
            foreach (var failure in failures)
            {
                sms.Results.Enqueue(new(DeliveryOutcome.NotAttempted, ErrorCode: failure));
                Assert.Equal(1, await originalWorker.ProcessBatchAsync(default));
                var current = await ReadSmsAsync(factory.Services, reminder.Id);
                Assert.Equal(OutboxMessageStatus.Pending, current.Status);
                Assert.Contains(failure, current.LastError);
                Assert.Equal(0, await originalWorker.ProcessBatchAsync(default));
                await using var scope = factory.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                Assert.False(await db.Set<SendQuotaUsage>().AnyAsync(x => x.MessageId == reminder.Id));
                clock.Now = current.NextAttemptAt;
            }

            Assert.True(clock.Now - firstAttemptAt > TimeSpan.FromMinutes(85));
            var reservation = before - await credits.BalanceAsync(organizationId, default);
            Assert.True(reservation > 0);
            using var first = NewWorker(factory.Services, clock);
            using var second = NewWorker(factory.Services, clock);
            Assert.Equal(
                1,
                (
                    await Task.WhenAll(first.ProcessBatchAsync(default), second.ProcessBatchAsync(default))
                ).Sum()
            );
            var accepted = await ReadSmsAsync(factory.Services, reminder.Id);
            Assert.Equal(OutboxMessageStatus.Accepted, accepted.Status);
            Assert.Equal(failures.Length + 1, accepted.AttemptCount);
            Assert.Equal(failures.Length + 1, sms.Sent.Count);
            Assert.All(sms.Sent, send => Assert.Equal(reminder.Id, send.MessageId));
            Assert.Equal(before - reservation, await credits.BalanceAsync(organizationId, default));
            await using var verification = factory.Services.CreateAsyncScope();
            var verificationDb = verification.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(
                reservation,
                await verificationDb
                    .Set<SendQuotaUsage>()
                    .Where(x => x.MessageId == reminder.Id)
                    .Select(x => x.Units)
                    .SingleAsync()
            );
        }

        [PostgresTheory]
        [InlineData("unknown", "+351912000491")]
        [InlineData("stale", "+351912000492")]
        [InlineData("cooldown", "+351912000493")]
        [InlineData("internal", "+351912000494")]
        [InlineData("event", "+351912000495")]
        [InlineData("no-time", "+351912000496")]
        [InlineData("at-start", "+351912000497")]
        [InlineData("rejected", "+351912000498")]
        public async Task Mandatory_retry_stops_when_a_later_attempt_is_not_proven_retryable(
            string scenario,
            string phone
        )
        {
            var cooldown = new RetryCooldown();
            var (factory, sms, clock, organizationId, reminder) = await ReminderDueAsync(
                phone,
                services =>
                {
                    if (scenario is "cooldown" or "internal")
                    {
                        services.RemoveAll<IRecipientCooldown>();
                        services.AddSingleton<IRecipientCooldown>(cooldown);
                    }
                }
            );
            await using var _ = factory;
            var credits = new SmsCreditService(bookings.Ledger, clock);
            var before = await credits.BalanceAsync(organizationId, default);
            var worker = factory.Services.GetRequiredService<OutboxProcessor>();
            for (var i = 0; i < 6; i++)
            {
                sms.Results.Enqueue(new(DeliveryOutcome.NotAttempted, ErrorCode: "usendit_http_429"));
                Assert.Equal(1, await worker.ProcessBatchAsync(default));
                var current = await ReadSmsAsync(factory.Services, reminder.Id);
                Assert.Equal(OutboxMessageStatus.Pending, current.Status);
                Assert.Equal(i + 1, current.AttemptCount);
                Assert.Contains("usendit_http_429", current.LastError);
                clock.Now = current.NextAttemptAt;
            }
            cooldown.Mode = scenario;
            if (scenario == "at-start")
                clock.Now = reminder.AppointmentStartsAt!.Value;
            if (scenario is "event" or "no-time")
            {
                var guard = factory.Services.GetRequiredService<IRecipientCooldown>();
                var reserved = await guard.ReserveAsync(
                    organizationId,
                    "sms",
                    scenario == "event" ? "+351912000489" : reminder.Recipient,
                    scenario == "event" ? reminder.EventKey : "outage-test-other-event",
                    scenario == "event" ? "event-owner" : "interval-owner",
                    default
                );
                Assert.True(reserved.Acquired);
                if (scenario == "no-time")
                    clock.Now = reminder.AppointmentStartsAt!.Value.AddSeconds(-10);
            }
            if (scenario == "unknown")
                sms.Results.Enqueue(new(DeliveryOutcome.Unknown, ErrorCode: "usendit_timeout"));
            if (scenario == "rejected")
                sms.Results.Enqueue(new(DeliveryOutcome.Rejected, ErrorCode: "usendit_insufficient_credits"));
            if (scenario == "stale")
            {
                await using var scope = factory.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                await db.Set<OutboxMessage>()
                    .Where(x => x.Id == reminder.Id)
                    .ExecuteUpdateAsync(set =>
                        set.SetProperty(x => x.Status, OutboxMessageStatus.Processing)
                            .SetProperty(x => x.NextAttemptAt, clock.Now.AddMinutes(-16))
                    );
            }

            if (scenario is "cooldown" or "internal" or "event")
            {
                for (var failures = 1; failures < 5; failures++)
                {
                    Assert.Equal(1, await worker.ProcessBatchAsync(default));
                    var pending = await ReadSmsAsync(factory.Services, reminder.Id);
                    Assert.Equal(OutboxMessageStatus.Pending, pending.Status);
                    Assert.Equal(6 + failures, pending.AttemptCount);
                    Assert.Equal(11, pending.MaxAttempts);
                    Assert.Equal(6, sms.Sent.Count);
                    clock.Now = pending.NextAttemptAt;
                }
            }

            Assert.Equal(scenario == "stale" ? 0 : 1, await worker.ProcessBatchAsync(default));
            var final = await ReadSmsAsync(factory.Services, reminder.Id);
            Assert.Equal(
                scenario is "unknown" or "stale" ? OutboxMessageStatus.Unknown : OutboxMessageStatus.Failed,
                final.Status
            );
            Assert.Equal(
                scenario switch
                {
                    "stale" or "no-time" => 6,
                    "cooldown" or "internal" or "event" => 11,
                    _ => 7,
                },
                final.AttemptCount
            );
            if (scenario == "no-time")
                Assert.Contains("contacte o paciente", final.LastError);
            clock.Now = clock.Now.AddHours(1);
            Assert.Equal(0, await worker.ProcessBatchAsync(default));
            Assert.Equal(scenario is "unknown" or "rejected" ? 7 : 6, sms.Sent.Count);
            var balance = await credits.BalanceAsync(organizationId, default);
            if (scenario is "unknown" or "stale")
                Assert.True(balance < before);
            else
                Assert.Equal(before, balance);
        }

        [PostgresTheory]
        [InlineData("cancel")]
        [InlineData("reschedule")]
        [InlineData("refuse")]
        public async Task Mandatory_retry_revalidates_appointment_changes_and_refusal(string change)
        {
            var phone = change switch
            {
                "cancel" => "+351912000483",
                "reschedule" => "+351912000486",
                _ => "+351912000487",
            };
            var (factory, sms, clock, _, reminder) = await ReminderDueAsync(phone);
            await using var ownedFactory = factory;
            var worker = factory.Services.GetRequiredService<OutboxProcessor>();
            sms.Results.Enqueue(new(DeliveryOutcome.NotAttempted, ErrorCode: "usendit_http_403"));
            Assert.Equal(1, await worker.ProcessBatchAsync(default));
            var pending = await ReadSmsAsync(factory.Services, reminder.Id);
            Assert.Equal(OutboxMessageStatus.Pending, pending.Status);
            Assert.Contains("usendit_http_403", pending.LastError);

            using var client = await bookings.LoginAsync(factory);
            var appointment = reminder.AppointmentId!.Value;
            if (change == "refuse")
            {
                var detail = await client.GetFromJsonAsync<JsonElement>($"/api/appointments/{appointment}");
                var patient = detail.GetProperty("appointment").GetProperty("patientId").GetGuid();
                var path = $"/api/patients/{patient}/communication-preferences";
                var preferences = await client.GetFromJsonAsync<JsonElement>(path);
                using var refused = await SendAsync(
                    client,
                    HttpMethod.Put,
                    path,
                    new
                    {
                        transactionalSmsAllowed = false,
                        transactionalEmailAllowed = false,
                        promotionalSmsConsent = false,
                        promotionalEmailConsent = false,
                        version = preferences.GetProperty("version").GetInt32(),
                    }
                );
                Assert.True(refused.IsSuccessStatusCode, await refused.Content.ReadAsStringAsync());
            }
            else
            {
                var payload =
                    change == "reschedule"
                        ? new
                        {
                            startsAt = reminder.AppointmentStartsAt!.Value.AddDays(1),
                            durationMinutes = 30,
                        }
                        : null;
                using var changed = await SendAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/appointments/{appointment}/{change}",
                    payload,
                    version: 1
                );
                Assert.True(changed.IsSuccessStatusCode, await changed.Content.ReadAsStringAsync());
            }
            clock.Now = pending.NextAttemptAt;
            await worker.ProcessBatchAsync(default);
            Assert.Single(sms.Sent, x => x.MessageId == reminder.Id);
            Assert.Equal(
                change == "refuse" ? OutboxMessageStatus.Failed : OutboxMessageStatus.Cancelled,
                (await ReadSmsAsync(factory.Services, reminder.Id)).Status
            );
        }

        [PostgresFact]
        public async Task Rejected_provider_result_stays_failed_and_refund_error_is_logged_without_exception_text()
        {
            const string privateText = "Texto fictício confidencial";
            var credits = new Mock<ISmsCredits>();
            IServiceProvider? provider = null;
            OutboxMessageStatus? persistedAtRefund = null;
            credits
                .Setup(x =>
                    x.TryReserveAsync(
                        It.IsAny<Guid>(),
                        It.IsAny<Guid>(),
                        It.IsAny<int>(),
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(true);
            credits
                .Setup(x =>
                    x.RefundAsync(
                        It.IsAny<Guid>(),
                        It.IsAny<Guid>(),
                        It.IsAny<string>(),
                        It.IsAny<CancellationToken>()
                    )
                )
                .Returns(
                    async (Guid _, Guid messageId, string _, CancellationToken _) =>
                    {
                        persistedAtRefund = (await ReadSmsAsync(provider!, messageId)).Status;
                        throw new InvalidOperationException(privateText, new ArgumentException(privateText));
                    }
                );
            var (factory, sms, clock, _, reminder) = await ReminderDueAsync(
                "+351912000484",
                services =>
                {
                    services.RemoveAll<ISmsCredits>();
                    services.AddSingleton(credits.Object);
                }
            );
            await using var ownedFactory = factory;
            provider = factory.Services;
            var logger = new RecordingLogger();
            using var worker = NewWorker(factory.Services, clock, logger);
            sms.Results.Enqueue(new(DeliveryOutcome.Rejected, ErrorCode: "usendit_http_400"));

            Assert.Equal(1, await worker.ProcessBatchAsync(default));
            Assert.Equal(OutboxMessageStatus.Failed, persistedAtRefund);
            Assert.Equal(
                OutboxMessageStatus.Failed,
                (await ReadSmsAsync(factory.Services, reminder.Id)).Status
            );
            Assert.Contains("devolução de créditos", Assert.Single(logger.Errors));
            Assert.DoesNotContain(privateText, Assert.Single(logger.Errors));
        }

        [PostgresFact]
        public async Task Mandatory_retry_waits_for_a_channel_configuration_without_contacting_the_provider()
        {
            var gate = new RetryGate();
            var (factory, sms, clock, _, reminder) = await ReminderDueAsync(
                "+351912000485",
                services =>
                {
                    services.RemoveAll<IDeliveryGate>();
                    services.AddSingleton<IDeliveryGate>(gate);
                }
            );
            await using var ownedFactory = factory;
            var worker = factory.Services.GetRequiredService<OutboxProcessor>();
            gate.Ready = false;
            Assert.Equal(1, await worker.ProcessBatchAsync(default));
            Assert.Empty(sms.Sent);
            var pending = await ReadSmsAsync(factory.Services, reminder.Id);
            Assert.Equal(1, pending.AttemptCount);
            Assert.Equal(OutboxMessageStatus.Pending, pending.Status);
            Assert.Equal(clock.Now.AddMinutes(1), pending.NextAttemptAt);
            gate.Ready = true;
            clock.Now = pending.NextAttemptAt;
            Assert.Equal(1, await worker.ProcessBatchAsync(default));
            Assert.Equal(
                OutboxMessageStatus.Accepted,
                (await ReadSmsAsync(factory.Services, reminder.Id)).Status
            );
            Assert.Single(sms.Sent);
        }

        private sealed class RetryGate : IDeliveryGate
        {
            public bool Ready { get; set; } = true;
            public bool SendingEnabled => true;

            public bool ChannelReady(string channel) => Ready;
        }

        private sealed class RetryCooldown : IRecipientCooldown
        {
            public string? Mode { get; set; }

            public Task<RecipientReservation> ReserveAsync(
                Guid organizationId,
                string channel,
                string recipient,
                string eventKey,
                string? clientId,
                CancellationToken ct
            ) =>
                Mode == "internal"
                    ? throw new InvalidOperationException("Falha sintética")
                    : Task.FromResult(new RecipientReservation(Mode != "cooldown"));

            public Task ReleaseAsync(
                Guid organizationId,
                string channel,
                string eventKey,
                CancellationToken ct
            ) => Task.CompletedTask;
        }

        private sealed class RecordingLogger : ILogger<OutboxProcessor>
        {
            public List<string> Errors { get; } = [];

            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter
            )
            {
                if (logLevel == LogLevel.Error)
                {
                    Assert.Null(exception);
                    Errors.Add(formatter(state, exception));
                }
            }
        }

        private async Task<(
            WebApplicationFactory<Program> Factory,
            FakeSms Sms,
            RetryClock Clock,
            Guid Organization,
            OutboxMessage Reminder
        )> ReminderDueAsync(
            string phone,
            Action<IServiceCollection>? configure = null,
            IReadOnlyDictionary<string, string>? settings = null
        )
        {
            var clock = new RetryClock();
            var sms = new FakeSms();
            var (factory, organization, appointment) = await bookings.BookedAsync(
                sms,
                phone,
                services =>
                {
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(clock);
                    configure?.Invoke(services);
                },
                settings: settings,
                startsAt: clock.Now.AddDays(2),
                onlyReminders: true
            );
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var reminder = await db.Set<OutboxMessage>()
                .AsNoTracking()
                .SingleAsync(x =>
                    x.AppointmentId == appointment && x.MessageType == AppointmentNotificationPlanner.Reminder
                );
            clock.Now = reminder.NextAttemptAt;
            return (factory, sms, clock, organization, reminder);
        }

        [PostgresFact]
        public async Task Same_phone_mandatory_reminders_recover_without_losing_the_second_after_cooldown()
        {
            const string phone = "+351912000488";
            var (factory, sms, clock, _, first) = await ReminderDueAsync(
                phone,
                settings: new Dictionary<string, string>
                {
                    ["Communications:Limits:ProviderFailuresBeforeBlocking"] = "12",
                }
            );
            await using var ownedFactory = factory;
            var due = clock.Now;
            clock.Now = due.AddDays(-1);
            using var client = await bookings.LoginAsync(factory);
            var patient = await CreatedAsync(
                await SendAsync(
                    client,
                    HttpMethod.Post,
                    "/api/patients",
                    new { name = "Segundo paciente", phone }
                )
            );
            var practitioner = await FixtureStaffProvisioning.PractitionerAsync(
                fixture,
                "Segundo profissional"
            );
            Guid serviceId;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                serviceId = await db
                    .Appointments.Where(x => x.Id == first.AppointmentId)
                    .Select(x => x.ServiceId)
                    .SingleAsync();
            }
            var appointment = await CreatedAsync(
                await SendAsync(
                    client,
                    HttpMethod.Post,
                    "/api/appointments",
                    new
                    {
                        patientId = patient,
                        serviceId,
                        practitionerId = practitioner,
                        startsAt = first.AppointmentStartsAt,
                    },
                    key: Guid.NewGuid().ToString()
                )
            );
            Guid secondId;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                secondId = await db.Set<OutboxMessage>()
                    .Where(x => x.AppointmentId == appointment)
                    .Select(x => x.Id)
                    .SingleAsync();
            }

            clock.Now = due;
            var worker = factory.Services.GetRequiredService<OutboxProcessor>();
            for (var i = 0; i < 6; i++)
            {
                sms.Results.Enqueue(new(DeliveryOutcome.NotAttempted, ErrorCode: "usendit_http_429"));
                sms.Results.Enqueue(new(DeliveryOutcome.NotAttempted, ErrorCode: "usendit_http_429"));
                Assert.Equal(2, await worker.ProcessBatchAsync(default));
                var left = await ReadSmsAsync(factory.Services, first.Id);
                var right = await ReadSmsAsync(factory.Services, secondId);
                Assert.Equal(OutboxMessageStatus.Pending, left.Status);
                Assert.Equal(OutboxMessageStatus.Pending, right.Status);
                Assert.Equal(i + 1, left.AttemptCount);
                Assert.Equal(left.AttemptCount, right.AttemptCount);
                Assert.Contains("usendit_http_429", left.LastError);
                Assert.Contains("usendit_http_429", right.LastError);
                clock.Now = new[] { left.NextAttemptAt, right.NextAttemptAt }.Max();
            }
            Assert.Equal(12, sms.Sent.Count);
            var successful = new System.Collections.Concurrent.ConcurrentQueue<(Guid Id, long Timestamp)>();
            sms.OnSend = submission => successful.Enqueue((submission.MessageId, Stopwatch.GetTimestamp()));
            using var other = NewWorker(factory.Services, clock);
            Assert.Equal(
                2,
                (
                    await Task.WhenAll(worker.ProcessBatchAsync(default), other.ProcessBatchAsync(default))
                ).Sum()
            );
            var sent = Assert.Single(successful);
            var waitingId = sent.Id == first.Id ? secondId : first.Id;
            var waiting = await ReadSmsAsync(factory.Services, waitingId);
            Assert.Equal(OutboxMessageStatus.Pending, waiting.Status);
            Assert.Equal(6, waiting.AttemptCount);
            Assert.InRange(
                waiting.NextAttemptAt - clock.Now,
                TimeSpan.FromSeconds(55),
                TimeSpan.FromSeconds(61)
            );
            Assert.Equal(0, await worker.ProcessBatchAsync(default));

            // The exclusion constraint uses PostgreSQL time, so advance both the actual interval and the worker clock.
            await Task.Delay(TimeSpan.FromSeconds(61));
            clock.Now = waiting.NextAttemptAt;
            Assert.Equal(
                1,
                (
                    await Task.WhenAll(worker.ProcessBatchAsync(default), other.ProcessBatchAsync(default))
                ).Sum()
            );
            Assert.Equal(2, successful.Count);
            var recovered = Assert.Single(successful, x => x.Id == waitingId);
            Assert.True(
                Stopwatch.GetElapsedTime(sent.Timestamp, recovered.Timestamp) >= TimeSpan.FromSeconds(60)
            );
            Assert.Equal(
                OutboxMessageStatus.Accepted,
                (await ReadSmsAsync(factory.Services, first.Id)).Status
            );
            Assert.Equal(
                OutboxMessageStatus.Accepted,
                (await ReadSmsAsync(factory.Services, secondId)).Status
            );
        }

        [PostgresFact]
        public async Task Stalled_worker_that_lost_claim_never_releases_cooldown_or_refunds_credits()
        {
            const string phone = "+351912000489";
            LostClaimCooldown? cooldown = null;
            var (factory, sms, _, organization, reminder) = await ReminderDueAsync(
                phone,
                services =>
                {
                    services.RemoveAll<IRecipientCooldown>();
                    services.AddSingleton<IRecipientCooldown>(sp =>
                    {
                        cooldown = new LostClaimCooldown(sp.GetRequiredService<IServiceScopeFactory>());
                        return cooldown;
                    });
                }
            );
            await using var ownedFactory = factory;
            var credits = factory.Services.GetRequiredService<ISmsCredits>();
            var balanceBefore = await credits.BalanceAsync(organization, default);

            var worker = factory.Services.GetRequiredService<OutboxProcessor>();
            Assert.Equal(1, await worker.ProcessBatchAsync(default));

            Assert.Empty(sms.Sent);
            Assert.NotNull(cooldown);
            Assert.Equal(1, cooldown!.ReserveCalls);
            // The claim was already overtaken before PrepareProviderRequestAsync: never release cooldown or refund.
            Assert.Equal(0, cooldown.ReleaseCalls);
            Assert.Equal(
                OutboxMessageStatus.Unknown,
                (await ReadSmsAsync(factory.Services, reminder.Id)).Status
            );
            Assert.True(await credits.BalanceAsync(organization, default) < balanceBefore);
        }

        [PostgresFact]
        public async Task Unreadable_sms_account_retries_mandatory_reminder_until_deadline_without_burning_budget()
        {
            const string phone = "+351912000490";
            var accountSource = new FailingSmsAccountSource();
            var (factory, sms, clock, _, reminder) = await ReminderDueAsync(
                phone,
                services =>
                {
                    services.RemoveAll<ISmsAccountSource>();
                    services.AddSingleton<ISmsAccountSource>(accountSource);
                }
            );
            await using var ownedFactory = factory;
            var worker = factory.Services.GetRequiredService<OutboxProcessor>();
            accountSource.Failing = true;

            // Six consecutive account-read failures must not exhaust the 5-attempt budget for mandatory SMS.
            for (var i = 1; i <= 6; i++)
            {
                Assert.Equal(1, await worker.ProcessBatchAsync(default));
                Assert.Empty(sms.Sent);
                var pending = await ReadSmsAsync(factory.Services, reminder.Id);
                Assert.Equal(OutboxMessageStatus.Pending, pending.Status);
                Assert.Equal(i, pending.AttemptCount);
                Assert.Equal(5 + i, pending.MaxAttempts);
                Assert.Contains("Conta SMS da organização ilegível", pending.LastError);
                clock.Now = pending.NextAttemptAt;
            }

            accountSource.Failing = false;
            Assert.Equal(1, await worker.ProcessBatchAsync(default));
            Assert.Equal(
                OutboxMessageStatus.Accepted,
                (await ReadSmsAsync(factory.Services, reminder.Id)).Status
            );
            Assert.Single(sms.Sent);
        }

        private sealed class FailingSmsAccountSource : ISmsAccountSource
        {
            public bool Failing { get; set; }

            public Task<IReadOnlyDictionary<string, string?>?> LoadAsync(
                Guid organizationId,
                CancellationToken ct
            ) =>
                Failing
                    ? throw new InvalidOperationException("Chave de cifra SMS indisponível")
                    : Task.FromResult<IReadOnlyDictionary<string, string?>?>(null);
        }

        private sealed class LostClaimCooldown(IServiceScopeFactory scopes) : IRecipientCooldown
        {
            public int ReserveCalls { get; private set; }
            public int ReleaseCalls { get; private set; }

            public async Task<RecipientReservation> ReserveAsync(
                Guid organizationId,
                string channel,
                string recipient,
                string eventKey,
                string? clientId,
                CancellationToken ct
            )
            {
                ReserveCalls++;
                // Simulate stale recovery overtaking the row after this worker reserved credits and cooldown.
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                await db.Set<OutboxMessage>()
                    .Where(x => x.OrganizationId == organizationId && x.EventKey == eventKey)
                    .ExecuteUpdateAsync(
                        set => set.SetProperty(x => x.Status, OutboxMessageStatus.Unknown),
                        ct
                    );
                return new RecipientReservation(true);
            }

            public Task ReleaseAsync(
                Guid organizationId,
                string channel,
                string eventKey,
                CancellationToken ct
            )
            {
                ReleaseCalls++;
                return Task.CompletedTask;
            }
        }

        [PostgresFact]
        public async Task Cooldown_release_commits_atomically_with_pending_transition()
        {
            const string phone = "+351912000488";
            var observedPendingCommit = false;
            var reservationsVisibleAtCommit = -1;
            Guid targetMessageId = Guid.Empty;
            Guid targetOrganizationId = Guid.Empty;
            string? targetEventHash = null;
            NpgsqlDataSource? observerDataSource = null;

            var interceptor = new CommitObserverInterceptor(async ct =>
            {
                if (targetMessageId == Guid.Empty || targetEventHash is null || observerDataSource is null)
                    return;
                await using var statusCmd = observerDataSource.CreateCommand(
                    """SELECT "Status" FROM communications.outbox_messages WHERE "Id" = $1"""
                );
                statusCmd.Parameters.Add(new() { Value = targetMessageId });
                var status = await statusCmd.ExecuteScalarAsync(ct);
                if (status is int s && s == (int)OutboxMessageStatus.Pending)
                {
                    observedPendingCommit = true;
                    await using var countCmd = observerDataSource.CreateCommand(
                        """
                        SELECT COUNT(*) FROM communications.communication_reservations
                        WHERE "OrganizationId" = $1 AND "Channel" = 'sms' AND "EventKey" = $2
                        """
                    );
                    countCmd.Parameters.Add(new() { Value = targetOrganizationId });
                    countCmd.Parameters.Add(new() { Value = targetEventHash });
                    reservationsVisibleAtCommit = Convert.ToInt32(await countCmd.ExecuteScalarAsync(ct));
                }
            });

            var (factory, sms, _, organization, reminder) = await ReminderDueAsync(
                phone,
                services =>
                {
                    services.ConfigureDbContext<ApplicationDbContext>(options =>
                        options.AddInterceptors(interceptor)
                    );
                }
            );
            await using var ownedFactory = factory;
            var hashKey = factory.Services.GetRequiredService<IConfiguration>()[
                "Communications:RecipientHashKey"
            ]!;
            targetOrganizationId = organization;
            targetMessageId = reminder.Id;
            targetEventHash = Convert.ToHexString(
                HMACSHA256.HashData(
                    Encoding.UTF8.GetBytes(hashKey),
                    Encoding.UTF8.GetBytes($"{organization:N}:event:{reminder.EventKey.Trim()}")
                )
            );
            observerDataSource = bookings.Ledger;

            sms.Results.Enqueue(new(DeliveryOutcome.NotAttempted, ErrorCode: "usendit_unreachable"));
            var worker = factory.Services.GetRequiredService<OutboxProcessor>();
            Assert.Equal(1, await worker.ProcessBatchAsync(default));

            Assert.True(observedPendingCommit);
            Assert.Equal(0, reservationsVisibleAtCommit);
        }

        [PostgresFact]
        public async Task Credit_refund_commits_atomically_with_failed_transition()
        {
            const string phone = "+351912000487";
            var observedFailedCommit = false;
            int? balanceVisibleAtCommit = null;
            Guid targetMessageId = Guid.Empty;
            Guid targetOrganizationId = Guid.Empty;
            NpgsqlDataSource? observerDataSource = null;

            var interceptor = new CommitObserverInterceptor(async ct =>
            {
                if (targetMessageId == Guid.Empty || observerDataSource is null)
                    return;
                await using var statusCmd = observerDataSource.CreateCommand(
                    """SELECT "Status" FROM communications.outbox_messages WHERE "Id" = $1"""
                );
                statusCmd.Parameters.Add(new() { Value = targetMessageId });
                var status = await statusCmd.ExecuteScalarAsync(ct);
                if (status is int s && s == (int)OutboxMessageStatus.Failed)
                {
                    observedFailedCommit = true;
                    await using var balCmd = observerDataSource.CreateCommand(
                        """SELECT "Balance" FROM communications.sms_wallets WHERE "OrganizationId" = $1"""
                    );
                    balCmd.Parameters.Add(new() { Value = targetOrganizationId });
                    balanceVisibleAtCommit = await balCmd.ExecuteScalarAsync(ct) as int?;
                }
            });

            var (factory, sms, _, organization, reminder) = await ReminderDueAsync(
                phone,
                services =>
                {
                    services.ConfigureDbContext<ApplicationDbContext>(options =>
                        options.AddInterceptors(interceptor)
                    );
                }
            );
            await using var ownedFactory = factory;
            var credits = factory.Services.GetRequiredService<ISmsCredits>();
            var balanceBefore = await credits.BalanceAsync(organization, default);
            targetOrganizationId = organization;
            targetMessageId = reminder.Id;
            observerDataSource = bookings.Ledger;

            sms.Results.Enqueue(new(DeliveryOutcome.Rejected, ErrorCode: "usendit_http_400"));
            var worker = factory.Services.GetRequiredService<OutboxProcessor>();
            Assert.Equal(1, await worker.ProcessBatchAsync(default));

            Assert.True(observedFailedCommit);
            Assert.Equal(balanceBefore, balanceVisibleAtCommit);
        }

        private sealed class CommitObserverInterceptor(Func<CancellationToken, Task> onCommitted)
            : DbTransactionInterceptor
        {
            public override async Task TransactionCommittedAsync(
                DbTransaction transaction,
                TransactionEndEventData eventData,
                CancellationToken cancellationToken = default
            )
            {
                await onCommitted(cancellationToken);
                await base.TransactionCommittedAsync(transaction, eventData, cancellationToken);
            }
        }

        private static OutboxProcessor NewWorker(
            IServiceProvider services,
            TimeProvider clock,
            ILogger<OutboxProcessor>? logger = null
        ) =>
            new(
                services.GetRequiredService<IServiceScopeFactory>(),
                services.GetRequiredService<IDeliveryGate>(),
                clock,
                services.GetRequiredService<SmsAccountConfiguration>(),
                logger ?? NullLogger<OutboxProcessor>.Instance
            );

        private static async Task<OutboxMessage> ReadSmsAsync(IServiceProvider services, Guid id)
        {
            await using var scope = services.CreateAsyncScope();
            return await scope
                .ServiceProvider.GetRequiredService<ApplicationDbContext>()
                .Set<OutboxMessage>()
                .AsNoTracking()
                .SingleAsync(x => x.Id == id);
        }
    }
}
