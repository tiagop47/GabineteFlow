using System.Collections.Concurrent;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

// PostgreSQL concurrency regression tests for GabineteFlow.Communications (skipped without GABINETEFLOW_TEST_POSTGRES).
public sealed class CommunicationsConcurrencyTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private NpgsqlDataSource? ledger;
    private NpgsqlDataSource Ledger => ledger ??= NpgsqlDataSource.Create(fixture.Connection);

    private sealed class OpenGate : IDeliveryGate
    {
        public bool SendingEnabled => true;
    }

    private sealed class SwitchGate : IDeliveryGate
    {
        public bool Open { get; set; }
        public bool SendingEnabled => Open;
    }

    private sealed class DatabasePort(ApplicationDbContext db) : ICommunicationsDatabase
    {
        public DbContext Context => db;
    }

    private sealed class StaticClock(DateTimeOffset now) : TimeProvider
    {
        private long ticks = now.UtcTicks;

        public void Set(DateTimeOffset value) => Interlocked.Exchange(ref ticks, value.UtcTicks);

        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);
    }

    private sealed class ThrowingAccountSource : ISmsAccountSource
    {
        public Task<IReadOnlyDictionary<string, string?>?> LoadAsync(
            Guid organizationId,
            CancellationToken ct
        ) => throw new InvalidOperationException("Chave Data Protection indisponível (teste).");
    }

    private sealed class AllLicensed : ICommunicationsLicensing
    {
        public Task<bool> IsLicensedAsync(Guid organizationId, CancellationToken ct) => Task.FromResult(true);

        public Task<bool> IsChannelLicensedAsync(Guid organizationId, string channel, CancellationToken ct) =>
            Task.FromResult(true);
    }

    private sealed class ControllableSmsGateway : ISmsGateway, ISmsBalanceReader
    {
        public Func<SmsSubmission, CancellationToken, Task<GatewayResult>>? OnSendAsync { get; set; }
        public Func<Guid, CancellationToken, Task<GatewayResult>>? OnReconcileAsync { get; set; }
        public Func<CancellationToken, Task<(int? Credits, string? Error)>>? OnReadBalanceAsync { get; set; }
        public ConcurrentBag<Guid> ReconciledIds { get; } = [];

        public Task<GatewayResult> SendAsync(SmsSubmission message, CancellationToken ct) =>
            OnSendAsync is not null
                ? OnSendAsync(message, ct)
                : Task.FromResult(new GatewayResult(DeliveryOutcome.Accepted, "ext-" + message.MessageId));

        public Task<GatewayResult> ReconcileAsync(Guid messageId, CancellationToken ct)
        {
            ReconciledIds.Add(messageId);
            return OnReconcileAsync is not null
                ? OnReconcileAsync(messageId, ct)
                : Task.FromResult(new GatewayResult(DeliveryOutcome.Accepted, "event:" + messageId));
        }

        public Task<(int? Credits, string? Error)> ReadBalanceAsync(CancellationToken ct) =>
            OnReadBalanceAsync is not null
                ? OnReadBalanceAsync(ct)
                : Task.FromResult<(int?, string?)>((10, null));
    }

    private sealed class FakeEmailGateway : IEmailGateway
    {
        public Task<GatewayResult> SendAsync(EmailSubmission message, CancellationToken ct) =>
            Task.FromResult(new GatewayResult(DeliveryOutcome.Accepted, "email-" + message.MessageId));
    }

    [PostgresFact]
    public async Task WithdrawPending_never_overwrites_message_claimed_or_accepted_by_concurrent_worker()
    {
        var (organization, clinic, appointment, reminderId, _) = await SeedAppointmentWithReminderAsync(
            "+351912100001"
        );
        // Add a second still-pending message for the same appointment to confirm Pending rows ARE cancelled.
        Guid stillPendingId;
        await using (var setupScope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = setupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var pending = OutboxMessage.Create(
                clinic,
                organization,
                "sms",
                "+351912100001",
                "Paciente",
                null,
                "Segundo pendente",
                "pending-extra-" + Guid.NewGuid(),
                AppointmentNotificationPlanner.Reminder,
                notBefore: DateTimeOffset.UtcNow.AddHours(12),
                appointmentId: appointment.Id,
                appointmentStartsAt: appointment.StartsAt
            );
            db.Set<OutboxMessage>().Add(pending);
            await db.SaveChangesAsync();
            stillPendingId = pending.Id;
        }

        using var barrier = new Barrier(2);

        // Connection B: claims reminderId (Pending -> Processing -> Accepted) while Connection A is about to withdraw.
        var workerTask = Task.Run(async () =>
        {
            await using var conn = await Ledger.OpenConnectionAsync();
            await using var tx = await conn.BeginTransactionAsync();
            await using (
                var claim = new NpgsqlCommand(
                    """
                    UPDATE communications.outbox_messages
                    SET "Status" = 1, "NextAttemptAt" = now()
                    WHERE "Id" = $1 AND "Status" = 0
                    """,
                    conn,
                    tx
                )
            )
            {
                claim.Parameters.AddWithValue(reminderId);
                Assert.Equal(1, await claim.ExecuteNonQueryAsync());
            }
            // Hold lock across barrier so Connection A's WithdrawPending races directly with the claim/accept.
            barrier.SignalAndWait(TimeSpan.FromSeconds(10));
            await using (
                var accept = new NpgsqlCommand(
                    """
                    UPDATE communications.outbox_messages
                    SET "Status" = 4, "AcceptedAt" = now(), "ExternalMessageId" = 'provider-accepted-1'
                    WHERE "Id" = $1 AND "Status" = 1
                    """,
                    conn,
                    tx
                )
            )
            {
                accept.Parameters.AddWithValue(reminderId);
                Assert.Equal(1, await accept.ExecuteNonQueryAsync());
            }
            await tx.CommitAsync();
        });

        // Connection A: cancels the appointment and invokes AppointmentNotificationInterceptor (WithdrawPendingAsync).
        var cancelTask = Task.Run(async () =>
        {
            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var tracked = await db.Appointments.SingleAsync(x => x.Id == appointment.Id);
            await using var tx = await db.Database.BeginTransactionAsync();
            tracked.Transition(AppointmentStatus.Cancelled, DateTimeOffset.UtcNow);
            barrier.SignalAndWait(TimeSpan.FromSeconds(10));
            var interceptor = new AppointmentNotificationInterceptor(
                new OpenGate(),
                scope.ServiceProvider,
                TimeProvider.System,
                NullLogger<AppointmentNotificationInterceptor>.Instance
            );
            await interceptor.PlanAppointmentAsync(
                db,
                tracked,
                AppointmentEvent.Cancelled,
                DateTimeOffset.UtcNow,
                default
            );
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        });

        await Task.WhenAll(workerTask, cancelTask);

        await using var checkScope = fixture.Factory.Services.CreateAsyncScope();
        var checkDb = checkScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var accepted = await checkDb.Set<OutboxMessage>().AsNoTracking().SingleAsync(x => x.Id == reminderId);
        var cancelled = await checkDb
            .Set<OutboxMessage>()
            .AsNoTracking()
            .SingleAsync(x => x.Id == stillPendingId);

        Assert.Equal(OutboxMessageStatus.Accepted, accepted.Status);
        Assert.Equal("provider-accepted-1", accepted.ExternalMessageId);
        Assert.Equal(OutboxMessageStatus.Cancelled, cancelled.Status);
    }

    [PostgresFact]
    public async Task Sms_account_source_failure_withdraws_the_old_reminder_and_recovery_plans_the_new_one()
    {
        var (_, clinic, appointment, reminderId, _) = await SeedAppointmentWithReminderAsync(
            "+351912100002",
            email: "utente-email@example.invalid"
        );
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var emailTemplate = new MessageTemplate(
                clinic,
                "Reagendamento Email",
                "email",
                "Consulta reagendada",
                "A sua consulta de {{data_consulta}} foi reagendada.",
                DateTimeOffset.UtcNow
            );
            db.Set<MessageTemplate>().Add(emailTemplate);
            var settings = await db.Set<CommunicationSettings>().SingleAsync(x => x.ClinicId == clinic);
            settings.Change(
                smsEnabled: true,
                emailEnabled: true,
                smsSender: "Gabinete",
                confirmationTemplateId: settings.ConfirmationTemplateId,
                reminderTemplateId: settings.ReminderTemplateId,
                reminderHoursBefore: 24,
                rescheduleTemplateId: emailTemplate.Id,
                cancellationTemplateId: settings.CancellationTemplateId,
                quietHoursStart: null,
                quietHoursEnd: null,
                now: DateTimeOffset.UtcNow
            );
            await db.SaveChangesAsync();
        }

        var baseline = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Communications:Delivery:Mode"] = "Sandbox",
                    ["Communications:RecipientHashKey"] = "test-only-stable-hmac-key-at-least-32-characters",
                    ["Communications:AllowedRecipients:0"] = "utente-email@example.invalid",
                    ["Mailgun:ApiKey"] = "mailgun-key",
                    ["Mailgun:Domain"] = "example.invalid",
                    ["Mailgun:WebhookSigningKey"] = "webhook-key",
                    ["Communications:Limits:EmailsPerOrganizationPerDay"] = "100",
                    ["Communications:Limits:EmailsPlatformPerDay"] = "100",
                }
            )
            .Build();
        var accounts = new SmsAccountConfiguration(baseline, storedAccounts: true);
        var delivery = new DeliveryConfiguration(accounts);
        var services = new ServiceCollection();
        services.AddSingleton(accounts);
        services.AddSingleton<ISmsAccountSource, ThrowingAccountSource>();
        services.AddSingleton<ICommunicationsLicensing, AllLicensed>();
        using var sp = services.BuildServiceProvider();
        var newStart = appointment.StartsAt.AddDays(1);
        newStart = newStart.AddTicks(-(newStart.Ticks % 10));

        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var tracked = await db.Appointments.SingleAsync(x => x.Id == appointment.Id);
            await using var tx = await db.Database.BeginTransactionAsync();
            tracked.Reschedule(newStart, 30);
            var interceptor = new AppointmentNotificationInterceptor(
                delivery,
                sp,
                TimeProvider.System,
                NullLogger<AppointmentNotificationInterceptor>.Instance
            );
            await interceptor.PlanAppointmentAsync(
                db,
                tracked,
                AppointmentEvent.Rescheduled,
                DateTimeOffset.UtcNow,
                default
            );
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }

        await using var verifyScope = fixture.Factory.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var rows = await verifyDb
            .Set<OutboxMessage>()
            .AsNoTracking()
            .Where(x => x.AppointmentId == appointment.Id)
            .ToListAsync();

        var oldReminder = Assert.Single(rows);
        Assert.Equal(reminderId, oldReminder.Id);
        Assert.Equal(OutboxMessageStatus.Cancelled, oldReminder.Status);

        await using var factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(collection =>
            {
                collection.RemoveAll<ISmsAccountSource>();
                collection.RemoveAll<IDeliveryGate>();
                collection.AddSingleton<IDeliveryGate, OpenGate>();
                collection.RemoveAll<ICommunicationsLicensing>();
                collection.AddSingleton<ICommunicationsLicensing, AllLicensed>();
            });
        });
        var recovery = factory.Services.GetRequiredService<ReminderRecovery>();
        await recovery.RunOnceAsync(default);
        await recovery.RunOnceAsync(default);

        var recovered = await verifyDb
            .Set<OutboxMessage>()
            .AsNoTracking()
            .Where(x => x.AppointmentId == appointment.Id && x.Status != OutboxMessageStatus.Cancelled)
            .ToListAsync();
        var reminder = Assert.Single(recovered);
        Assert.Equal(AppointmentNotificationPlanner.Reminder, reminder.MessageType);
        Assert.Equal("sms", reminder.Channel);
        Assert.Equal(newStart, reminder.AppointmentStartsAt);
        Assert.Equal(newStart.AddHours(-24), reminder.NextAttemptAt);
    }

    [PostgresFact]
    public async Task Planning_withdrawals_without_an_appointment_transaction_is_refused()
    {
        var (_, _, appointment, reminderId, _) = await SeedAppointmentWithReminderAsync("+351912100004");
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var interceptor = new AppointmentNotificationInterceptor(
            new OpenGate(),
            scope.ServiceProvider,
            TimeProvider.System,
            NullLogger<AppointmentNotificationInterceptor>.Instance
        );
        Assert.Null(db.Database.CurrentTransaction);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            interceptor.PlanAppointmentAsync(
                db,
                appointment,
                AppointmentEvent.Cancelled,
                DateTimeOffset.UtcNow,
                default
            )
        );
        Assert.Equal(
            OutboxMessageStatus.Pending,
            await db.Set<OutboxMessage>().Where(x => x.Id == reminderId).Select(x => x.Status).SingleAsync()
        );
    }

    [PostgresFact]
    public async Task Failed_appointment_save_rolls_back_reminder_withdrawal()
    {
        var (_, _, appointment, reminderId, _) = await SeedAppointmentWithReminderAsync("+351912100005");
        using var provider = new ServiceCollection()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
            .BuildServiceProvider();
        var interceptor = new AppointmentNotificationInterceptor(
            new OpenGate(),
            provider,
            TimeProvider.System,
            NullLogger<AppointmentNotificationInterceptor>.Instance
        );
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(fixture.Connection)
            .AddInterceptors(interceptor)
            .Options;
        await using (var db = new ApplicationDbContext(options))
        {
            var tracked = await db.Appointments.SingleAsync(x => x.Id == appointment.Id);
            tracked.Transition(AppointmentStatus.Cancelled, DateTimeOffset.UtcNow);
            db.Entry(tracked).Property(x => x.Version).OriginalValue = -1;
            Assert.Null(db.Database.CurrentTransaction);
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
        }

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var verify = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(
            AppointmentStatus.Scheduled,
            await verify.Appointments.Where(x => x.Id == appointment.Id).Select(x => x.Status).SingleAsync()
        );
        Assert.Equal(
            OutboxMessageStatus.Pending,
            await verify
                .Set<OutboxMessage>()
                .Where(x => x.Id == reminderId)
                .Select(x => x.Status)
                .SingleAsync()
        );
    }

    [PostgresFact]
    public async Task SmsCreditService_concurrent_refund_and_settle_only_apply_one_terminal_entry()
    {
        var organization = await EnsureOrganizationAsync(Guid.NewGuid());
        var credits = new SmsCreditService(Ledger, TimeProvider.System);
        await credits.AdjustAsync("operador", organization, 40, "Pacote concorrência", default);

        for (var i = 0; i < 8; i++)
        {
            var messageId = Guid.NewGuid();
            Assert.True(await credits.TryReserveAsync(organization, messageId, 4, default));

            using var barrier = new Barrier(2);
            var refund = Task.Run(async () =>
            {
                barrier.SignalAndWait(TimeSpan.FromSeconds(10));
                await credits.RefundAsync(organization, messageId, "não enviado", default);
            });
            var settle = Task.Run(async () =>
            {
                barrier.SignalAndWait(TimeSpan.FromSeconds(10));
                await credits.SettleAsync(organization, messageId, 1, default);
            });
            await Task.WhenAll(refund, settle);

            var ledgerEntries = (await credits.LedgerAsync(organization, 500, default))
                .Where(x => x.MessageId == messageId)
                .ToList();
            var terminal = ledgerEntries
                .Where(x => x.Kind is SmsLedgerKind.Refund or SmsLedgerKind.Settle)
                .ToList();
            Assert.Single(terminal);
        }

        var allLedger = await credits.LedgerAsync(organization, 500, default);
        var balance = await credits.BalanceAsync(organization, default);
        Assert.Equal(balance, allLedger.Sum(x => x.Amount));
        Assert.True(balance >= 0);
    }

    [PostgresFact]
    public async Task SmsCreditService_retry_reserve_succeeds_at_zero_balance_and_settle_never_makes_balance_negative()
    {
        var organization = await EnsureOrganizationAsync(Guid.NewGuid());
        var credits = new SmsCreditService(Ledger, TimeProvider.System);
        await credits.AdjustAsync("operador", organization, 1, "Crédito único", default);

        var messageId = Guid.NewGuid();
        Assert.True(await credits.TryReserveAsync(organization, messageId, 1, default));
        Assert.Equal(0, await credits.BalanceAsync(organization, default));

        // Retry of the same message must reuse its existing reservation even though the remaining balance is 0.
        Assert.True(await credits.TryReserveAsync(organization, messageId, 1, default));
        Assert.Equal(0, await credits.BalanceAsync(organization, default));

        // Provider billed more than reserved while balance is 0: wallet must never become negative and ledger must match.
        await credits.SettleAsync(organization, messageId, 4, default);
        var balance = await credits.BalanceAsync(organization, default);
        Assert.Equal(0, balance);
        var entries = await credits.LedgerAsync(organization, 50, default);
        Assert.Equal(balance, entries.Sum(x => x.Amount));
    }

    [PostgresFact]
    public async Task ReminderRecovery_concurrent_with_version_increment_queues_single_reminder()
    {
        var gate = new SwitchGate { Open = false };
        await using var factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting(
                "Communications:RecipientHashKey",
                "test-only-stable-hmac-key-at-least-32-characters"
            );
            builder.UseSetting("Communications:AllowedRecipients:0", "+351912100003");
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
                services.AddSingleton<IDeliveryGate>(gate);
                services.RemoveAll<ICommunicationsLicensing>();
                services.AddSingleton<ICommunicationsLicensing, AllLicensed>();
            });
        });

        var (_, clinic, appointment, _, _) = await SeedAppointmentWithReminderAsync(
            "+351912100003",
            createReminder: false
        );
        gate.Open = true;
        var recovery = factory.Services.GetRequiredService<ReminderRecovery>();

        using var barrier = new Barrier(3);
        var workerA = Task.Run(async () =>
        {
            barrier.SignalAndWait(TimeSpan.FromSeconds(10));
            return await recovery.RunOnceAsync(default);
        });
        var workerB = Task.Run(async () =>
        {
            barrier.SignalAndWait(TimeSpan.FromSeconds(10));
            return await recovery.RunOnceAsync(default);
        });
        var confirmTask = Task.Run(async () =>
        {
            barrier.SignalAndWait(TimeSpan.FromSeconds(10));
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var appt = await db.Appointments.SingleAsync(x => x.Id == appointment.Id);
            appt.Transition(AppointmentStatus.Confirmed, DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
        });

        await Task.WhenAll(workerA, workerB, confirmTask);

        await using var check = factory.Services.CreateAsyncScope();
        var reminders = await check
            .ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Set<OutboxMessage>()
            .AsNoTracking()
            .Where(x =>
                x.ClinicId == clinic
                && x.AppointmentId == appointment.Id
                && x.MessageType == AppointmentNotificationPlanner.Reminder
                && x.Status != OutboxMessageStatus.Cancelled
            )
            .ToListAsync();
        Assert.Single(reminders);
    }

    [PostgresFact]
    public async Task OutboxProcessor_cancellation_during_send_never_strands_message_in_processing()
    {
        var sms = new ControllableSmsGateway();
        await using var factory = CreateDispatchFactory(sms, "+351912100004");
        var (organization, _, _, msgAcceptedId, _) = await SeedAppointmentWithReminderAsync(
            "+351912100004",
            dueNow: true
        );
        var credits = new SmsCreditService(Ledger, TimeProvider.System);
        await credits.AdjustAsync("operador", organization, 10, "Saldo shutdown", default);
        var worker = factory.Services.GetRequiredService<OutboxProcessor>();

        // Case 1: Host shutdown arrives while SendAsync is in flight and provider returns Accepted.
        using (var cts = new CancellationTokenSource())
        {
            sms.OnSendAsync = (submission, ct) =>
            {
                Assert.Equal(CancellationToken.None, ct);
                cts.Cancel();
                return Task.FromResult(
                    new GatewayResult(DeliveryOutcome.Accepted, "ext-ok", CreditsSpent: 1)
                );
            };
            await worker.ProcessBatchAsync(cts.Token);
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var msg = await scope
                .ServiceProvider.GetRequiredService<ApplicationDbContext>()
                .Set<OutboxMessage>()
                .AsNoTracking()
                .SingleAsync(x => x.Id == msgAcceptedId);
            Assert.Equal(OutboxMessageStatus.Accepted, msg.Status);
            Assert.Equal("ext-ok", msg.ExternalMessageId);
        }

        // Case 2: SendAsync throws OperationCanceledException after attempted = true -> Unknown immediately.
        // Use a fresh organization so RecipientGuard's 60 s cooldown from Case 1 does not block the attempt.
        var (org2, _, _, msgAbortedId, _) = await SeedAppointmentWithReminderAsync(
            "+351912100004",
            dueNow: true
        );
        await credits.AdjustAsync("operador", org2, 10, "Saldo shutdown 2", default);
        using (var cts = new CancellationTokenSource())
        {
            sms.OnSendAsync = (_, _) =>
            {
                cts.Cancel();
                throw new OperationCanceledException("aborted");
            };
            await worker.ProcessBatchAsync(cts.Token);
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var msg = await scope
                .ServiceProvider.GetRequiredService<ApplicationDbContext>()
                .Set<OutboxMessage>()
                .AsNoTracking()
                .SingleAsync(x => x.Id == msgAbortedId);
            Assert.Equal(OutboxMessageStatus.Unknown, msg.Status);
        }
    }

    [PostgresFact]
    public async Task ReconcileAsync_concurrent_workers_reconcile_each_unknown_message_once()
    {
        var sms = new ControllableSmsGateway();
        await using var factory = CreateDispatchFactory(sms, "+351912100005");
        var organization = await EnsureOrganizationAsync(Guid.NewGuid());
        var clinic = Guid.NewGuid();
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Clinics.Add(new Clinic(clinic, "Reconcile Clinic"));
            db.ClinicOrganizations.Add(new ClinicOrganization(clinic, organization));
            foreach (var id in ids)
            {
                var msg = OutboxMessage.Create(
                    clinic,
                    organization,
                    "sms",
                    "+351912100005",
                    null,
                    null,
                    "Consulta",
                    "reconcile-race-" + id,
                    AppointmentNotificationPlanner.Reminder
                );
                msg.MarkUnknown("timeout");
                db.Set<OutboxMessage>().Add(msg);
            }
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE communications.outbox_messages
                SET "NextAttemptAt" = now() - interval '10 minutes'
                WHERE "ClinicId" = {clinic} AND "Status" = {(int)OutboxMessageStatus.Unknown}
                """
            );
        }

        sms.OnReconcileAsync = async (id, _) =>
        {
            await Task.Delay(150);
            return new GatewayResult(DeliveryOutcome.Accepted, "event:" + id);
        };

        var worker = factory.Services.GetRequiredService<OutboxProcessor>();
        using var barrier = new Barrier(2);
        var t1 = Task.Run(async () =>
        {
            barrier.SignalAndWait(TimeSpan.FromSeconds(10));
            return await worker.ReconcileAsync(default);
        });
        var t2 = Task.Run(async () =>
        {
            barrier.SignalAndWait(TimeSpan.FromSeconds(10));
            return await worker.ReconcileAsync(default);
        });
        await Task.WhenAll(t1, t2);

        var reconciled = sms.ReconciledIds.ToList();
        Assert.Equal(reconciled.Distinct().Count(), reconciled.Count);
    }

    [PostgresFact]
    public async Task SmsBalanceMonitor_concurrent_first_reads_never_fail_with_23505_and_keep_latest_timestamp()
    {
        var organization = await EnsureOrganizationAsync(Guid.NewGuid());
        var clinic = Guid.NewGuid();
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Clinics.Add(new Clinic(clinic, "Balance Clinic"));
            db.ClinicOrganizations.Add(new ClinicOrganization(clinic, organization));
            await db.SaveChangesAsync();
        }

        var t1 = new DateTimeOffset(2031, 6, 1, 10, 0, 0, TimeSpan.Zero);
        var t2 = t1.AddMinutes(1);
        var baseline = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Communications:Delivery:Mode"] = "Sandbox",
                    ["Communications:RecipientHashKey"] = "test-only-stable-hmac-key-at-least-32-characters",
                    ["Communications:AllowedRecipients:0"] = "+351912100006",
                    ["USendit:Username"] = "subuser",
                    ["USendit:Password"] = "secret",
                    ["USendit:CreditsPerSegmentPortugal"] = "1",
                    ["USendit:CreditsPerSegmentInternational"] = "4",
                    ["Communications:Limits:SmsCreditsPerOrganizationPerDay"] = "100",
                    ["Communications:Limits:SmsCreditsPlatformPerDay"] = "100",
                }
            )
            .Build();
        var accounts = new SmsAccountConfiguration(baseline, storedAccounts: false, singleAccount: true);
        var delivery = new DeliveryConfiguration(accounts);

        var olderDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var newerDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var olderGateway = new ControllableSmsGateway
        {
            OnReadBalanceAsync = async _ =>
            {
                olderDone.TrySetResult();
                // Wait until the newer reading has been persisted so this older reading attempts to overwrite it.
                await newerDone.Task.WaitAsync(TimeSpan.FromSeconds(10));
                return (50, null);
            },
        };
        var newerGateway = new ControllableSmsGateway
        {
            OnReadBalanceAsync = async _ =>
            {
                await olderDone.Task.WaitAsync(TimeSpan.FromSeconds(10));
                return (42, null);
            },
        };

        var scopeFactory = fixture.Factory.Services.GetRequiredService<IServiceScopeFactory>();
        var monitorOlder = new SmsBalanceMonitor(
            scopeFactory,
            accounts,
            delivery,
            olderGateway,
            new StaticClock(t1),
            NullLogger<SmsBalanceMonitor>.Instance
        );
        var monitorNewer = new SmsBalanceMonitor(
            scopeFactory,
            accounts,
            delivery,
            newerGateway,
            new StaticClock(t2),
            NullLogger<SmsBalanceMonitor>.Instance
        );

        var olderTask = Task.Run(() => monitorOlder.RunOnceAsync(default));
        var newerTask = Task.Run(async () =>
        {
            var count = await monitorNewer.RunOnceAsync(default);
            newerDone.TrySetResult();
            return count;
        });

        await Task.WhenAll(olderTask, newerTask);

        await using var check = fixture.Factory.Services.CreateAsyncScope();
        var reading = await check
            .ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Set<SmsBalanceReading>()
            .AsNoTracking()
            .SingleAsync(x => x.OrganizationId == organization);
        Assert.Equal(42, reading.Credits);
        Assert.Equal(t2, reading.CheckedAt);
    }

    [PostgresFact]
    public async Task PreferencesService_WithdrawAllAsync_inside_transaction_handles_concurrent_update_without_conflict()
    {
        var (organization, clinic, appointment, _, _) = await SeedAppointmentWithReminderAsync(
            "+351912100007",
            createReminder: false
        );
        using var barrier = new Barrier(2);

        var withdrawTask = Task.Run(async () =>
        {
            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await using var tx = await db.Database.BeginTransactionAsync();
            barrier.SignalAndWait(TimeSpan.FromSeconds(10));
            var service = new PreferencesService(new DatabasePort(db), TimeProvider.System);
            await service.WithdrawAllAsync(organization, appointment.PatientId, "actor-erase", default);
            await tx.CommitAsync();
        });

        var updateTask = Task.Run(async () =>
        {
            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            barrier.SignalAndWait(TimeSpan.FromSeconds(10));
            var service = new PreferencesService(new DatabasePort(db), TimeProvider.System);
            try
            {
                await service.UpdateAsync(
                    clinic,
                    "actor-ui",
                    organization,
                    appointment.PatientId,
                    new UpdatePatientCommunicationPreferences(true, true, false, false, 1, true),
                    default
                );
            }
            catch (GabineteFlow.Domain.Exceptions.StaleVersionException)
            {
                // Expected if WithdrawAll committed first.
            }
        });

        await Task.WhenAll(withdrawTask, updateTask);

        await using var check = fixture.Factory.Services.CreateAsyncScope();
        var saved = await check
            .ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Set<CommunicationPreferences>()
            .AsNoTracking()
            .SingleAsync(x => x.OrganizationId == organization && x.PatientId == appointment.PatientId);
        Assert.False(saved.TransactionalSmsAllowed);
        Assert.False(saved.TransactionalEmailAllowed);
        Assert.False(saved.PromotionalSmsConsent);
        Assert.False(saved.PromotionalEmailConsent);
        Assert.False(saved.BirthdaySmsAllowed);
    }

    private WebApplicationFactory<Program> CreateDispatchFactory(ControllableSmsGateway sms, string phone) =>
        fixture.Factory.WithWebHostBuilder(builder =>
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
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISmsAccountSource>();
                services.RemoveAll<StoredSmsAccounts>();
                services.RemoveAll<SingleSmsAccount>();
                services.RemoveAll<IDeliveryGate>();
                services.AddSingleton<IDeliveryGate, OpenGate>();
                services.RemoveAll<ICommunicationsLicensing>();
                services.AddSingleton<ICommunicationsLicensing, AllLicensed>();
                services.RemoveAll<ISmsGateway>();
                services.AddSingleton<ISmsGateway>(sms);
                services.RemoveAll<IEmailGateway>();
                services.AddSingleton<IEmailGateway, FakeEmailGateway>();
            });
        });

    private async Task<Guid> EnsureOrganizationAsync(Guid organizationId)
    {
        await using var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        await admin.Database.MigrateAsync();
        if (!await admin.Organizations.AnyAsync(x => x.Id == organizationId))
        {
            admin.Organizations.Add(
                new Organization(organizationId, "Org Teste Concorrência", null, null, DateTimeOffset.UtcNow)
            );
            await admin.SaveChangesAsync();
        }
        return organizationId;
    }

    private async Task<(
        Guid OrganizationId,
        Guid ClinicId,
        Appointment Appointment,
        Guid ReminderId,
        Guid TemplateId
    )> SeedAppointmentWithReminderAsync(
        string phone,
        string? email = null,
        bool createReminder = true,
        bool dueNow = false,
        Guid? organizationId = null
    )
    {
        var org = await EnsureOrganizationAsync(organizationId ?? Guid.NewGuid());
        var clinic = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Clinics.Add(new Clinic(clinic, "Clínica Concorrência"));
        db.ClinicOrganizations.Add(new ClinicOrganization(clinic, org));
        var template = new MessageTemplate(
            clinic,
            "Lembrete",
            "sms",
            null,
            "Consulta {{data_consulta}} {{hora_consulta}}",
            now
        );
        db.Set<MessageTemplate>().Add(template);
        var settings = new CommunicationSettings(clinic, now);
        settings.Change(
            true,
            false,
            "Gabinete",
            template.Id,
            template.Id,
            24,
            template.Id,
            template.Id,
            null,
            null,
            now
        );
        db.Set<CommunicationSettings>().Add(settings);
        var service = new Service(clinic, "Fisioterapia", 30, 20);
        var practitioner = new Practitioner(clinic, "Dra. Marta");
        var patient = new Patient(org, "Paciente Teste", now, email: email, phone: phone);
        db.AddRange(service, practitioner, patient);
        var appointment = Appointment.Schedule(
            clinic,
            patient,
            service,
            practitioner,
            now.AddDays(3),
            null,
            null,
            null
        );
        db.Appointments.Add(appointment);
        var reminderId = Guid.Empty;
        if (createReminder)
        {
            var reminder = OutboxMessage.Create(
                clinic,
                org,
                "sms",
                phone,
                patient.Name,
                null,
                "Consulta teste",
                "seed-reminder-" + Guid.NewGuid(),
                AppointmentNotificationPlanner.Reminder,
                notBefore: dueNow ? now.AddMinutes(-1) : now.AddDays(2),
                appointmentId: appointment.Id,
                templateId: template.Id,
                segments: 1,
                appointmentStartsAt: appointment.StartsAt
            );
            db.Set<OutboxMessage>().Add(reminder);
            reminderId = reminder.Id;
        }
        await db.SaveChangesAsync();
        return (org, clinic, appointment, reminderId, template.Id);
    }
}
