using System.Collections.Concurrent;
using System.Data.Common;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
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
                    ["Resend:ApiKey"] = "resend-key",
                    ["Resend:FromEmail"] = "no-reply@example.invalid",
                    ["Resend:WebhookSigningSecret"] = "whsec_AQID",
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

        // (a) Old SMS reminder withdrawn, (b) reschedule email still planned despite SMS account read failure.
        Assert.Equal(2, rows.Count);
        var oldReminder = Assert.Single(rows, x => x.Id == reminderId);
        Assert.Equal(OutboxMessageStatus.Cancelled, oldReminder.Status);
        var rescheduleEmail = Assert.Single(rows, x => x.Id != reminderId);
        Assert.Equal("email", rescheduleEmail.Channel);
        Assert.Equal(AppointmentNotificationPlanner.Reschedule, rescheduleEmail.MessageType);
        Assert.Equal(OutboxMessageStatus.Pending, rescheduleEmail.Status);

        // Seed an email reminder for the same slot to prove ReminderRecovery is channel-aware (Claude D1):
        // an existing email reminder must NOT prevent recovering the clinic's missing SMS reminder.
        var existingEmailReminder = OutboxMessage.Create(
            clinic,
            appointment.OrganizationId,
            "email",
            "utente-email@example.invalid",
            "Paciente Teste",
            "Lembrete Email",
            "Lembrete por email",
            "email-reminder-existing-" + Guid.NewGuid(),
            AppointmentNotificationPlanner.Reminder,
            notBefore: newStart.AddHours(-24),
            appointmentId: appointment.Id,
            appointmentStartsAt: newStart
        );
        verifyDb.Set<OutboxMessage>().Add(existingEmailReminder);
        await verifyDb.SaveChangesAsync();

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
        // (c) SMS reminder recovered once the account is readable again; (d) repeated pass produces no duplicate.
        await recovery.RunOnceAsync(default);
        await recovery.RunOnceAsync(default);

        var recoveredSmsReminders = await verifyDb
            .Set<OutboxMessage>()
            .AsNoTracking()
            .Where(x =>
                x.AppointmentId == appointment.Id
                && x.Channel == "sms"
                && x.MessageType == AppointmentNotificationPlanner.Reminder
                && x.Status != OutboxMessageStatus.Cancelled
            )
            .ToListAsync();
        var reminder = Assert.Single(recoveredSmsReminders);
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
        await credits.AdjustAsync(
            "operador",
            organization,
            40,
            "Pacote concorrência",
            Guid.NewGuid(),
            default
        );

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
        await credits.AdjustAsync("operador", organization, 1, "Crédito único", Guid.NewGuid(), default);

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
        await credits.AdjustAsync("operador", organization, 10, "Saldo shutdown", Guid.NewGuid(), default);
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
        await credits.AdjustAsync("operador", org2, 10, "Saldo shutdown 2", Guid.NewGuid(), default);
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
    public async Task PatientPrivacyService_AnonymizeAsync_withdraws_preferences_inside_transaction_under_concurrent_update()
    {
        var (organization, clinic, appointment, _, _) = await SeedAppointmentWithReminderAsync(
            "+351912100007",
            createReminder: false
        );
        // Cancel the seeded future appointment so PatientPrivacyService.AnonymizeAsync is permitted.
        await using (var prep = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = prep.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var appt = await db.Appointments.SingleAsync(x => x.Id == appointment.Id);
            appt.Transition(AppointmentStatus.Cancelled, DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
        }

        using var barrier = new Barrier(2);
        var context = new ClinicContext(clinic, "actor-erase");

        var anonymizeTask = Task.Run(async () =>
        {
            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            var privacy = scope.ServiceProvider.GetRequiredService<PatientPrivacyService>();
            barrier.SignalAndWait(TimeSpan.FromSeconds(10));
            await privacy.AnonymizeAsync(
                context,
                appointment.PatientId,
                new AnonymizePatient("Paciente Teste", 1),
                default
            );
        });

        var updateTask = Task.Run(async () =>
        {
            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var service = new PreferencesService(new DatabasePort(db), TimeProvider.System);
            barrier.SignalAndWait(TimeSpan.FromSeconds(10));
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
                // Expected if AnonymizeAsync committed first.
            }
            catch (GabineteFlow.Domain.Exceptions.DomainException)
            {
                // Expected if UpdateAsync observed the anonymized/inactive patient.
            }
        });

        await Task.WhenAll(anonymizeTask, updateTask);

        await using var check = fixture.Factory.Services.CreateAsyncScope();
        var checkDb = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var patient = await checkDb
            .Patients.AsNoTracking()
            .SingleAsync(x => x.OrganizationId == organization && x.Id == appointment.PatientId);
        Assert.True(patient.IsAnonymized);
        var saved = await checkDb
            .Set<CommunicationPreferences>()
            .AsNoTracking()
            .SingleAsync(x => x.OrganizationId == organization && x.PatientId == appointment.PatientId);
        Assert.False(saved.TransactionalSmsAllowed);
        Assert.False(saved.TransactionalEmailAllowed);
        Assert.False(saved.PromotionalSmsConsent);
        Assert.False(saved.PromotionalEmailConsent);
        Assert.False(saved.BirthdaySmsAllowed);
    }

    [PostgresFact]
    public async Task ReconcileOneAsync_fences_before_moving_credits_settles_accepted_and_persists_failed_at()
    {
        var t0 = new DateTimeOffset(2031, 7, 1, 10, 0, 0, TimeSpan.Zero);
        var clock = new StaticClock(t0);
        var organization = await EnsureOrganizationAsync(Guid.NewGuid());
        var clinic = Guid.NewGuid();
        var credits = new SmsCreditService(Ledger, clock);
        await credits.AdjustAsync(
            "operador",
            organization,
            10,
            "Pacote reconciliação",
            Guid.NewGuid(),
            default
        );

        Guid acceptedId;
        Guid rejectedId;
        await using (var setup = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = setup.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Clinics.Add(new Clinic(clinic, "Reconcile Fencing Clinic"));
            db.ClinicOrganizations.Add(new ClinicOrganization(clinic, organization));

            var msgAccepted = OutboxMessage.Create(
                clinic,
                organization,
                "sms",
                "+351912100008",
                "Ana",
                null,
                "Consulta",
                "reconcile-fence-accepted-" + Guid.NewGuid(),
                AppointmentNotificationPlanner.Reminder,
                createdAt: t0.AddMinutes(-20)
            );
            msgAccepted.MarkUnknown("timeout");
            db.Set<OutboxMessage>().Add(msgAccepted);

            var msgRejected = OutboxMessage.Create(
                clinic,
                organization,
                "sms",
                "+351912100009",
                "Bruno",
                null,
                "Consulta",
                "reconcile-fence-rejected-" + Guid.NewGuid(),
                AppointmentNotificationPlanner.Reminder,
                createdAt: t0.AddMinutes(-20)
            );
            msgRejected.MarkUnknown("timeout");
            db.Set<OutboxMessage>().Add(msgRejected);

            await db.SaveChangesAsync();
            acceptedId = msgAccepted.Id;
            rejectedId = msgRejected.Id;

            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE communications.outbox_messages
                SET "NextAttemptAt" = {t0.AddMinutes(-10)}
                WHERE "Id" = {acceptedId}
                """
            );
            // Keep rejectedId out of the first reconciliation pass until we test the clean Rejected path.
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE communications.outbox_messages
                SET "NextAttemptAt" = {t0.AddHours(1)}
                WHERE "Id" = {rejectedId}
                """
            );
        }

        Assert.True(await credits.TryReserveAsync(organization, acceptedId, 2, default));
        Assert.True(await credits.TryReserveAsync(organization, rejectedId, 3, default));
        Assert.Equal(5, await credits.BalanceAsync(organization, default));

        var staleStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var winnerDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callCount = 0;

        var sms = new ControllableSmsGateway
        {
            OnReconcileAsync = async (id, _) =>
            {
                if (id == acceptedId)
                {
                    if (Interlocked.Increment(ref callCount) == 1)
                    {
                        staleStarted.TrySetResult();
                        await winnerDone.Task.WaitAsync(TimeSpan.FromSeconds(10));
                        // Stale worker concludes Rejected AFTER Worker B already accepted and settled the row.
                        return new GatewayResult(DeliveryOutcome.Rejected, ErrorCode: "stale_no_event");
                    }
                    return new GatewayResult(DeliveryOutcome.Accepted, MessageId: "event:won");
                }
                return new GatewayResult(DeliveryOutcome.Rejected, ErrorCode: "confirmed_rejected");
            },
        };

        await using var factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting(
                "Communications:RecipientHashKey",
                "test-only-stable-hmac-key-at-least-32-characters"
            );
            builder.UseSetting("Communications:AllowedRecipients:0", "+351912100008");
            builder.UseSetting("Communications:AllowedRecipients:1", "+351912100009");
            builder.UseSetting("USendit:CreditsPerSegmentPortugal", "1");
            builder.UseSetting("USendit:CreditsPerSegmentInternational", "4");
            builder.UseSetting("Communications:Limits:SmsCreditsPerOrganizationPerDay", "1000");
            builder.UseSetting("Communications:Limits:SmsCreditsPlatformPerDay", "1000");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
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

        var worker = factory.Services.GetRequiredService<OutboxProcessor>();
        var staleTask = Task.Run(() => worker.ReconcileAsync(default));
        await staleStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Advance past ReconcileEvery (5 min) so Worker B legitimately re-claims and wins acceptedId.
        clock.Set(t0.AddMinutes(6));
        await worker.ReconcileAsync(default);
        winnerDone.TrySetResult();
        await staleTask;

        await using (var check = factory.Services.CreateAsyncScope())
        {
            var row = await check
                .ServiceProvider.GetRequiredService<ApplicationDbContext>()
                .Set<OutboxMessage>()
                .AsNoTracking()
                .SingleAsync(x => x.Id == acceptedId);
            Assert.Equal(OutboxMessageStatus.Accepted, row.Status);
            Assert.Equal("event:won", row.ExternalMessageId);
        }

        var acceptedLedger = (await credits.LedgerAsync(organization, 100, default))
            .Where(x => x.MessageId == acceptedId)
            .ToList();
        Assert.Contains(acceptedLedger, x => x.Kind == SmsLedgerKind.Settle);
        Assert.DoesNotContain(acceptedLedger, x => x.Kind == SmsLedgerKind.Refund);
        Assert.Equal(5, await credits.BalanceAsync(organization, default));

        // Now verify the winning Rejected path persists FailedAt and refunds reserved credits.
        clock.Set(t0.AddHours(2));
        await worker.ReconcileAsync(default);

        await using (var check = factory.Services.CreateAsyncScope())
        {
            var row = await check
                .ServiceProvider.GetRequiredService<ApplicationDbContext>()
                .Set<OutboxMessage>()
                .AsNoTracking()
                .SingleAsync(x => x.Id == rejectedId);
            Assert.Equal(OutboxMessageStatus.Failed, row.Status);
            Assert.Equal(t0.AddHours(2), row.FailedAt);
        }
        var rejectedLedger = (await credits.LedgerAsync(organization, 100, default))
            .Where(x => x.MessageId == rejectedId)
            .ToList();
        Assert.Contains(rejectedLedger, x => x.Kind == SmsLedgerKind.Refund);
        Assert.Equal(8, await credits.BalanceAsync(organization, default));
    }

    private sealed class LockOrderRecorder : DbCommandInterceptor
    {
        public List<string> Events { get; } = [];

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default
        )
        {
            Record(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default
        )
        {
            Record(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void Record(DbCommand command)
        {
            var sql = command.CommandText;
            if (sql.Contains("pg_advisory_xact_lock", StringComparison.Ordinal))
            {
                var key = command.Parameters.Count > 0 ? command.Parameters[0].Value?.ToString() ?? "" : "";
                Events.Add("lock:" + key);
            }
            else if (
                sql.Contains("communications.outbox_messages", StringComparison.Ordinal)
                && sql.Contains("FOR UPDATE", StringComparison.OrdinalIgnoreCase)
            )
            {
                var id = command
                    .Parameters.Cast<DbParameter>()
                    .Select(p => p.Value)
                    .OfType<Guid>()
                    .Skip(1)
                    .FirstOrDefault();
                Events.Add("for-update:" + id);
            }
            else if (
                sql.Contains("UPDATE communications.outbox_messages", StringComparison.OrdinalIgnoreCase)
                || sql.Contains(
                    "UPDATE \"communications\".\"outbox_messages\"",
                    StringComparison.OrdinalIgnoreCase
                )
            )
            {
                Events.Add("update-outbox");
            }
        }
    }

    [PostgresFact]
    public async Task AppointmentNotificationInterceptor_and_ErasePatientMessages_follow_global_lock_order()
    {
        var (organization, clinic, appointment, firstReminderId, _) = await SeedAppointmentWithReminderAsync(
            "+351912100010"
        );
        Guid secondReminderId;
        await using (var setup = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = setup.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var extra = OutboxMessage.Create(
                clinic,
                organization,
                "sms",
                "+351912100010",
                "Paciente Teste",
                null,
                "Segundo lembrete",
                "order-check-" + Guid.NewGuid(),
                AppointmentNotificationPlanner.Reminder,
                notBefore: DateTimeOffset.UtcNow.AddHours(12),
                appointmentId: appointment.Id,
                appointmentStartsAt: appointment.StartsAt
            );
            db.Set<OutboxMessage>().Add(extra);
            await db.SaveChangesAsync();
            secondReminderId = extra.Id;
        }

        // 1. Interceptor must acquire appointment-notify -> message-privacy BEFORE WithdrawPendingAsync updates outbox rows.
        var notifyRecorder = new LockOrderRecorder();
        using var provider = new ServiceCollection()
            .AddSingleton<IConfiguration>(
                new ConfigurationBuilder()
                    .AddInMemoryCollection(
                        new Dictionary<string, string?>
                        {
                            ["Communications:RecipientHashKey"] =
                                "test-only-stable-hmac-key-at-least-32-characters",
                        }
                    )
                    .Build()
            )
            .AddSingleton<ICommunicationsLicensing, AllLicensed>()
            .BuildServiceProvider();
        var interceptor = new AppointmentNotificationInterceptor(
            new OpenGate(),
            provider,
            TimeProvider.System,
            NullLogger<AppointmentNotificationInterceptor>.Instance
        );
        var notifyOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(fixture.Connection)
            .AddInterceptors(interceptor, notifyRecorder)
            .Options;
        await using (var db = new ApplicationDbContext(notifyOptions))
        {
            var tracked = await db.Appointments.SingleAsync(x => x.Id == appointment.Id);
            tracked.Reschedule(tracked.StartsAt.AddDays(1), 30);
            await db.SaveChangesAsync();
        }

        var notifyLockIndex = notifyRecorder.Events.FindIndex(x =>
            x.StartsWith("lock:appointment-notify:", StringComparison.Ordinal)
        );
        var privacyLockIndex = notifyRecorder.Events.FindIndex(x =>
            x.StartsWith("lock:message-privacy:", StringComparison.Ordinal)
        );
        var updateIndex = notifyRecorder.Events.IndexOf("update-outbox");
        Assert.True(notifyLockIndex >= 0);
        Assert.True(privacyLockIndex > notifyLockIndex);
        Assert.True(updateIndex > privacyLockIndex);

        // 2. ErasePatientMessagesAsync must acquire message-privacy first, then FOR UPDATE rows in ascending Id order.
        var eraseRecorder = new LockOrderRecorder();
        var eraseOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(fixture.Connection)
            .AddInterceptors(eraseRecorder)
            .Options;
        await using (var db = new ApplicationDbContext(eraseOptions))
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            var privacyService = new CommunicationPrivacyService(
                new DatabasePort(db),
                provider.GetRequiredService<IConfiguration>()
            );
            await privacyService.ErasePatientMessagesAsync(organization, appointment.PatientId, default);
            await tx.CommitAsync();
        }

        var erasePrivacyIdx = eraseRecorder.Events.FindIndex(x =>
            x.StartsWith("lock:message-privacy:", StringComparison.Ordinal)
        );
        var lockedIds = eraseRecorder
            .Events.Where(x => x.StartsWith("for-update:", StringComparison.Ordinal))
            .Select(x => Guid.Parse(x["for-update:".Length..]))
            .ToList();
        Assert.Equal(0, erasePrivacyIdx);
        Assert.True(lockedIds.Count >= 2);
        Assert.Contains(firstReminderId, lockedIds);
        Assert.Contains(secondReminderId, lockedIds);
        Assert.Equal(lockedIds.OrderBy(x => x).ToList(), lockedIds);
    }

    [PostgresFact]
    public async Task Manual_credit_adjustment_commits_once_and_replays_the_original_balance()
    {
        var organization = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        var credits = new SmsCreditService(Ledger, TimeProvider.System);
        var results = await Task.WhenAll(
            Enumerable
                .Range(0, 8)
                .Select(_ => credits.AdjustAsync("operador", organization, 5, "Teste", requestId, default))
        );
        Assert.All(results, balance => Assert.Equal(5, balance));
        Assert.Single(await credits.LedgerAsync(organization, 10, default));
        Assert.Equal(
            7,
            await credits.AdjustAsync("operador", organization, 2, "Reforço", Guid.NewGuid(), default)
        );

        Assert.Equal(5, await credits.AdjustAsync("operador", organization, 5, "Teste", requestId, default));
        await Assert.ThrowsAsync<GabineteFlow.Domain.Exceptions.ConflictException>(() =>
            credits.AdjustAsync("operador", organization, -5, "Teste", requestId, default)
        );
        Assert.Equal(7, await credits.BalanceAsync(organization, default));
    }

    [PostgresFact]
    public async Task Cancellation_recording_provider_health_preserves_acceptance_and_prevents_resend()
    {
        const string phone = "+351912100019";
        var sends = 0;
        var sms = new ControllableSmsGateway
        {
            OnSendAsync = (_, _) =>
            {
                sends++;
                return Task.FromResult(
                    new GatewayResult(DeliveryOutcome.Accepted, "accepted-19", CreditsSpent: 1)
                );
            },
        };
        var guard = new Mock<ISendSafeguards>();
        guard.Setup(x => x.RecipientAllowed("sms", phone)).Returns(true);
        guard
            .Setup(x =>
                x.TryConsumeQuotaAsync(
                    It.IsAny<Guid>(),
                    It.IsAny<Guid>(),
                    "sms",
                    1,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(true);
        guard
            .Setup(x => x.RecordOutcomeAsync("sms", DeliveryOutcome.Accepted, CancellationToken.None))
            .ThrowsAsync(new OperationCanceledException("synthetic@example.invalid"));
        await using var baseline = CreateDispatchFactory(sms, phone);
        await using var factory = baseline.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISendSafeguards>();
                services.AddSingleton(guard.Object);
            })
        );
        var (organization, _, _, id, _) = await SeedAppointmentWithReminderAsync(phone, dueNow: true);
        var credits = new SmsCreditService(Ledger, TimeProvider.System);
        await credits.AdjustAsync("operador", organization, 10, "Saldo", Guid.NewGuid(), default);

        var worker = factory.Services.GetRequiredService<OutboxProcessor>();
        await worker.ProcessBatchAsync(default);
        await worker.ProcessBatchAsync(default);
        Assert.Equal(1, sends);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var sent = await db.Set<OutboxMessage>().SingleAsync(x => x.Id == id);
        Assert.Equal(OutboxMessageStatus.Accepted, sent.Status);
        Assert.Equal("accepted-19", sent.ExternalMessageId);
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
