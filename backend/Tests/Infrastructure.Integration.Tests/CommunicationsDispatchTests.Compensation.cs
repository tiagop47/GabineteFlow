using System.Data.Common;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class CommunicationsDispatchTests
{
    public sealed partial class RetryTests
    {
        [PostgresFact]
        public async Task Retry_after_failed_quota_release_checks_the_current_international_cost()
        {
            const string international = "+34612000479";
            var failure = new QuotaReleaseFailure();
            var (factory, sms, clock, _, reminder) = await ReminderDueAsync(
                "+351912000469",
                services =>
                {
                    services.UseSingleSmsAccount();
                    services.ConfigureDbContext<ApplicationDbContext>(options =>
                        options.AddInterceptors(failure)
                    );
                },
                new Dictionary<string, string>
                {
                    ["Communications:AllowedRecipients:1"] = international,
                    ["Communications:Limits:SmsCreditsPerOrganizationPerDay"] = "1",
                }
            );
            await using var ownedFactory = factory;
            failure.MessageId = reminder.Id;
            sms.Results.Enqueue(
                new GatewayResult(DeliveryOutcome.NotAttempted, ErrorCode: "usendit_http_429")
            );
            using var worker = NewWorker(factory.Services, clock);
            Assert.Equal(1, await worker.ProcessBatchAsync(default));
            var pending = await ReadSmsAsync(factory.Services, reminder.Id);
            Assert.Equal(OutboxMessageStatus.Pending, pending.Status);
            Assert.Single(sms.Sent, x => x.MessageId == reminder.Id);

            failure.MessageId = Guid.Empty;
            await bookings.ChangePhoneAsync(factory, reminder.AppointmentId!.Value, international);
            clock.Now = pending.NextAttemptAt;
            using var restartedWorker = NewWorker(factory.Services, clock);

            Assert.Equal(1, await restartedWorker.ProcessBatchAsync(default));

            Assert.Single(sms.Sent, x => x.MessageId == reminder.Id);
            var limited = await ReadSmsAsync(factory.Services, reminder.Id);
            Assert.True(limited.NextAttemptAt > clock.Now || limited.Status == OutboxMessageStatus.Failed);
        }

        [PostgresFact]
        public async Task Failed_compensation_preserves_a_proven_retry_and_dispatch_continues()
        {
            const string phone = "+351912000479";
            var failure = new QuotaReleaseFailure();
            var (factory, sms, clock, organization, reminder) = await ReminderDueAsync(
                phone,
                services =>
                    services.ConfigureDbContext<ApplicationDbContext>(options =>
                        options.AddInterceptors(failure)
                    )
            );
            await using var ownedFactory = factory;
            var neighbour = OutboxMessage.Create(
                fixture.ClinicId,
                organization,
                "sms",
                phone,
                null,
                null,
                "Aniversário de teste",
                Guid.NewGuid().ToString(),
                BirthdaySchedule.MessageType,
                notBefore: clock.Now.AddSeconds(1),
                expiresAt: clock.Now,
                createdAt: clock.Now
            );
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Add(neighbour);
            await db.SaveChangesAsync();
            clock.Now = clock.Now.AddSeconds(1);
            failure.MessageId = reminder.Id;
            sms.Results.Enqueue(
                new GatewayResult(DeliveryOutcome.NotAttempted, ErrorCode: "usendit_http_429")
            );
            var logger = new RecordingLogger();
            using var worker = NewWorker(factory.Services, clock, logger);

            Assert.Equal(2, await worker.ProcessBatchAsync(default));

            var pending = await ReadSmsAsync(factory.Services, reminder.Id);
            Assert.Equal(OutboxMessageStatus.Pending, pending.Status);
            Assert.Contains("usendit_http_429", pending.LastError);
            Assert.Equal(clock.Now.AddMinutes(1), pending.NextAttemptAt);
            Assert.Equal(
                OutboxMessageStatus.Failed,
                (await ReadSmsAsync(factory.Services, neighbour.Id)).Status
            );
            Assert.Single(sms.Sent, x => x.MessageId == reminder.Id);
            var logged = Assert.Single(logger.Errors);
            Assert.Contains("compensação pendente", logged);
            Assert.Contains(reminder.Id.ToString(), logged);
            Assert.DoesNotContain(QuotaReleaseFailure.PrivateText, logged);

            failure.MessageId = Guid.Empty;
            clock.Now = pending.NextAttemptAt;
            sms.Results.Enqueue(new GatewayResult(DeliveryOutcome.Accepted, "fixture-reminder"));
            using var restartedWorker = NewWorker(factory.Services, clock);

            Assert.Equal(1, await restartedWorker.ProcessBatchAsync(default));
            Assert.Equal(
                OutboxMessageStatus.Accepted,
                (await ReadSmsAsync(factory.Services, reminder.Id)).Status
            );
            Assert.Equal(2, sms.Sent.Count(x => x.MessageId == reminder.Id));
        }

        [PostgresFact]
        public async Task A_pre_deploy_reservation_with_a_random_id_is_released_on_retry()
        {
            const string phone = "+351912000483";
            var failure = new QuotaReleaseFailure();
            var (factory, sms, clock, _, reminder) = await ReminderDueAsync(
                phone,
                services =>
                    services.ConfigureDbContext<ApplicationDbContext>(options =>
                        options.AddInterceptors(failure)
                    )
            );
            await using var ownedFactory = factory;
            failure.MessageId = reminder.Id;
            sms.Results.Enqueue(
                new GatewayResult(DeliveryOutcome.NotAttempted, ErrorCode: "usendit_http_429")
            );
            using var worker = NewWorker(factory.Services, clock);

            Assert.Equal(1, await worker.ProcessBatchAsync(default));

            var pending = await ReadSmsAsync(factory.Services, reminder.Id);
            Assert.Equal(OutboxMessageStatus.Pending, pending.Status);
            Assert.Equal(1, pending.AttemptCount);

            // Simulate a pre-deploy reservation row whose primary key was a random Guid rather than message.Id.
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var legacyId = Guid.NewGuid();
                var updated = await db.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    UPDATE communications.communication_reservations
                    SET "Id" = {legacyId}
                    WHERE "Id" = {reminder.Id}
                    """
                );
                Assert.Equal(1, updated);
            }

            failure.MessageId = Guid.Empty;
            clock.Now = pending.NextAttemptAt;
            sms.Results.Enqueue(new GatewayResult(DeliveryOutcome.Accepted, "fixture-legacy-retry"));
            using var restartedWorker = NewWorker(factory.Services, clock);

            Assert.Equal(1, await restartedWorker.ProcessBatchAsync(default));
            Assert.Equal(
                OutboxMessageStatus.Accepted,
                (await ReadSmsAsync(factory.Services, reminder.Id)).Status
            );
            Assert.Equal(2, sms.Sent.Count(x => x.MessageId == reminder.Id));
        }

        [PostgresTheory]
        [InlineData(false, "+351912000478")]
        [InlineData(true, "+351912000474")]
        public async Task A_failed_compensation_refunds_the_terminal_sms_once_after_restart(
            bool switchedToProviderBalance,
            string phone
        )
        {
            var failure = new QuotaReleaseFailure();
            var (factory, sms, clock, organization, reminder) = await ReminderDueAsync(
                phone,
                services =>
                    services.ConfigureDbContext<ApplicationDbContext>(options =>
                        options.AddInterceptors(failure)
                    )
            );
            await using var ownedFactory = factory;
            var credits = factory.Services.GetRequiredService<ISmsCredits>();
            using var worker = NewWorker(factory.Services, clock);
            await worker.ReconcileWalletRefundsAsync(default);
            var balance = await credits.BalanceAsync(organization, default);
            sms.Results.Enqueue(
                new GatewayResult(DeliveryOutcome.NotAttempted, ErrorCode: "usendit_http_429")
            );
            Assert.Equal(1, await worker.ProcessBatchAsync(default));
            Assert.True(await credits.BalanceAsync(organization, default) < balance);

            failure.MessageId = reminder.Id;
            clock.Now = reminder.AppointmentStartsAt!.Value;
            Assert.Equal(1, await worker.ProcessBatchAsync(default));
            Assert.Equal(
                OutboxMessageStatus.Failed,
                (await ReadSmsAsync(factory.Services, reminder.Id)).Status
            );
            Assert.Single(sms.Sent);

            var services = factory.Services;
            var config = services.GetRequiredService<SmsAccountConfiguration>();
            var runtime = switchedToProviderBalance
                ? new SmsAccountConfiguration(config.Baseline, false, true)
                : config;

            OutboxProcessor Restart()
            {
                return new OutboxProcessor(
                    services.GetRequiredService<IServiceScopeFactory>(),
                    services.GetRequiredService<IDeliveryGate>(),
                    clock,
                    runtime,
                    NullLogger<OutboxProcessor>.Instance
                );
            }

            clock.Now = clock.Now.AddDays(181);
            var retention = new OutboxRetention(
                services.GetRequiredService<IServiceScopeFactory>(),
                config,
                clock,
                NullLogger<OutboxRetention>.Instance
            );
            await retention.RunOnceAsync(default);
            var retained = await ReadSmsAsync(services, reminder.Id);
            Assert.Equal(OutboxMessageStatus.Failed, retained.Status);
            Assert.Equal(ErasedRecipient.Prefix, retained.Recipient);
            Assert.Empty(retained.Content);
            Assert.Null(retained.LastError);

            using var first = Restart();
            using var second = Restart();
            await Task.WhenAll(first.ReconcileAsync(default), second.ReconcileAsync(default));
            await first.ReconcileAsync(default);
            Assert.Equal(balance, await credits.BalanceAsync(organization, default));
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var refunds = await db.Set<SmsLedgerEntry>()
                .Where(x =>
                    x.MessageId == reminder.Id
                    && x.OrganizationId == organization
                    && x.Kind == SmsLedgerKind.Refund
                )
                .ToListAsync();
            Assert.Single(refunds);
            await retention.RunOnceAsync(default);
            Assert.False(await db.Set<OutboxMessage>().AnyAsync(x => x.Id == reminder.Id));
        }

        [PostgresFact]
        public async Task A_cancelled_sms_with_a_reserved_wallet_debit_is_retained_until_reconciled_and_refunded_once()
        {
            var (factory, sms, clock, organization, reminder) = await ReminderDueAsync("+351912000481");
            await using var ownedFactory = factory;
            var credits = factory.Services.GetRequiredService<ISmsCredits>();
            using var worker = NewWorker(factory.Services, clock);
            await worker.ReconcileWalletRefundsAsync(default);
            var balance = await credits.BalanceAsync(organization, default);
            sms.Results.Enqueue(
                new GatewayResult(DeliveryOutcome.NotAttempted, ErrorCode: "usendit_http_429")
            );
            Assert.Equal(1, await worker.ProcessBatchAsync(default));
            Assert.True(await credits.BalanceAsync(organization, default) < balance);

            await using (var cancelScope = factory.Services.CreateAsyncScope())
            {
                var cancelDb = cancelScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var appointment = await cancelDb.Appointments.SingleAsync(x =>
                    x.Id == reminder.AppointmentId
                );
                appointment.Transition(AppointmentStatus.Cancelled, clock.Now);
                await cancelDb.SaveChangesAsync();
            }

            Assert.Equal(
                OutboxMessageStatus.Cancelled,
                (await ReadSmsAsync(factory.Services, reminder.Id)).Status
            );

            clock.Now = clock.Now.AddDays(181);
            var retention = new OutboxRetention(
                factory.Services.GetRequiredService<IServiceScopeFactory>(),
                factory.Services.GetRequiredService<SmsAccountConfiguration>(),
                clock,
                NullLogger<OutboxRetention>.Instance
            );
            await retention.RunOnceAsync(default);
            var retained = await ReadSmsAsync(factory.Services, reminder.Id);
            Assert.Equal(OutboxMessageStatus.Cancelled, retained.Status);
            Assert.Equal(ErasedRecipient.Prefix, retained.Recipient);
            Assert.Empty(retained.Content);
            Assert.Null(retained.LastError);

            await worker.ReconcileAsync(default);
            await worker.ReconcileAsync(default);
            Assert.Equal(balance, await credits.BalanceAsync(organization, default));

            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var refunds = await db.Set<SmsLedgerEntry>()
                .Where(x =>
                    x.MessageId == reminder.Id
                    && x.OrganizationId == organization
                    && x.Kind == SmsLedgerKind.Refund
                )
                .ToListAsync();
            Assert.Single(refunds);
            await retention.RunOnceAsync(default);
            Assert.False(await db.Set<OutboxMessage>().AnyAsync(x => x.Id == reminder.Id));
        }

        [PostgresFact]
        public async Task Unknown_sms_closed_by_the_operator_is_neither_reconciled_nor_resent()
        {
            var (factory, sms, clock, organization, reminder) = await ReminderDueAsync("+351912000899");
            await using var ownedFactory = factory;
            using var worker = NewWorker(factory.Services, clock);
            sms.Results.Enqueue(new GatewayResult(DeliveryOutcome.Unknown, ErrorCode: "usendit_timeout"));
            Assert.Equal(1, await worker.ProcessBatchAsync(default));
            var submitted = await ReadSmsAsync(factory.Services, reminder.Id);
            Assert.True(submitted.Status == OutboxMessageStatus.Unknown, submitted.LastError);
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                await using var transaction = await db.Database.BeginTransactionAsync();
                var closed = await SmsOperatorDisposition.CloseUnknownWithoutResendAsync(
                    db,
                    organization,
                    clock.Now,
                    [reminder.Id],
                    default
                );
                await transaction.CommitAsync();
                Assert.Equal([reminder.Id], closed);
            }

            // A provider answer of "not scheduled" would turn an open Unknown into Failed and refund it.
            sms.Reconciliation = new GatewayResult(
                DeliveryOutcome.Rejected,
                ErrorCode: "usendit_not_scheduled"
            );
            clock.Now = clock.Now.AddDays(2);
            Assert.Equal(0, await worker.ReconcileAsync(default));
            Assert.Equal(0, await worker.ProcessBatchAsync(default));

            var stored = await ReadSmsAsync(factory.Services, reminder.Id);
            Assert.Equal(OutboxMessageStatus.Unknown, stored.Status);
            Assert.NotNull(stored.OperatorClosedAt);
            Assert.Single(sms.Sent);
        }

        [PostgresFact]
        public async Task Wallet_refunds_reconcile_even_when_the_delivery_gate_is_off()
        {
            var (factory, sms, clock, organization, reminder) = await ReminderDueAsync("+351912000482");
            await using var ownedFactory = factory;
            var credits = factory.Services.GetRequiredService<ISmsCredits>();
            using var worker = NewWorker(factory.Services, clock);
            await worker.ReconcileWalletRefundsAsync(default);
            var balance = await credits.BalanceAsync(organization, default);
            sms.Results.Enqueue(
                new GatewayResult(DeliveryOutcome.NotAttempted, ErrorCode: "usendit_http_429")
            );
            Assert.Equal(1, await worker.ProcessBatchAsync(default));
            Assert.True(await credits.BalanceAsync(organization, default) < balance);

            await using (var cancelScope = factory.Services.CreateAsyncScope())
            {
                var cancelDb = cancelScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var appointment = await cancelDb.Appointments.SingleAsync(x =>
                    x.Id == reminder.AppointmentId
                );
                appointment.Transition(AppointmentStatus.Cancelled, clock.Now);
                await cancelDb.SaveChangesAsync();
            }

            var gateOff = new Mock<IDeliveryGate>();
            gateOff.SetupGet(x => x.SendingEnabled).Returns(false);
            var config = factory.Services.GetRequiredService<SmsAccountConfiguration>();
            var legacyOff = new SmsAccountConfiguration(config.Baseline, false, false);
            using var offWorker = new OutboxProcessor(
                factory.Services.GetRequiredService<IServiceScopeFactory>(),
                gateOff.Object,
                clock,
                legacyOff,
                NullLogger<OutboxProcessor>.Instance
            );

            Assert.Equal(0, await offWorker.ReconcileAsync(default));
            await offWorker.ReconcileWalletRefundsAsync(default);
            Assert.Equal(balance, await credits.BalanceAsync(organization, default));
        }

        [PostgresFact]
        public async Task A_rejected_sms_billed_by_the_provider_does_not_refund_the_internal_wallet()
        {
            var credits = new Mock<ISmsCredits>();
            var (factory, sms, _, _, reminder) = await ReminderDueAsync(
                "+351912000480",
                services =>
                {
                    services.UseSingleSmsAccount();
                    services.RemoveAll<ISmsCredits>();
                    services.AddSingleton(credits.Object);
                }
            );
            await using var ownedFactory = factory;
            sms.Results.Enqueue(new GatewayResult(DeliveryOutcome.Rejected, ErrorCode: "usendit_http_400"));

            var worker = factory.Services.GetRequiredService<OutboxProcessor>();
            Assert.Equal(1, await worker.ProcessBatchAsync(default));

            Assert.Equal(
                OutboxMessageStatus.Failed,
                (await ReadSmsAsync(factory.Services, reminder.Id)).Status
            );
            Assert.Single(sms.Sent, x => x.MessageId == reminder.Id);
            credits.Verify(
                x =>
                    x.RefundAsync(
                        It.IsAny<Guid>(),
                        reminder.Id,
                        It.IsAny<string>(),
                        It.IsAny<CancellationToken>()
                    ),
                Times.Never
            );
        }

        private sealed class QuotaReleaseFailure : DbCommandInterceptor
        {
            public const string PrivateText = "Texto fictício confidencial";
            public Guid MessageId { get; set; }

            public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<int> result,
                CancellationToken cancellationToken = default
            )
            {
                if (
                    command.CommandText.Contains("DELETE FROM communications.send_quota_usage")
                    && command.Parameters.Cast<DbParameter>().Any(x => Equals(x.Value, MessageId))
                )
                {
                    throw new InvalidOperationException(PrivateText, new ArgumentException(PrivateText));
                }

                return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
            }
        }
    }
}
