using System.Data.Common;
using GabineteFlow.Communications;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class CommunicationsDispatchTests
{
    public sealed partial class RetryTests
    {
        [PostgresTheory]
        [InlineData(true, PostgresErrorCodes.DeadlockDetected, "+351912000476")]
        [InlineData(false, PostgresErrorCodes.SerializationFailure, "+351912000501")]
        public async Task Transaction_conflict_preserves_the_proven_retry_without_resubmitting(
            bool duringUpdate,
            string sqlState,
            string phone
        )
        {
            var failure = new CompletionUpdateFailure(duringUpdate, sqlState);
            var (factory, sms, clock, _, reminder) = await ReminderDueAsync(
                phone,
                services =>
                    services.ConfigureDbContext<ApplicationDbContext>(options =>
                        options.AddInterceptors(failure, new CompletionCommitFailure(failure, sqlState))
                    )
            );
            await using var ownedFactory = factory;
            failure.MessageId = reminder.Id;
            sms.Results.Enqueue(
                new GatewayResult(DeliveryOutcome.NotAttempted, ErrorCode: "usendit_http_429")
            );

            var logger = new RecordingLogger();
            using var worker = NewWorker(factory.Services, clock, logger);
            Assert.Equal(1, await worker.ProcessBatchAsync(default));

            var pending = await ReadSmsAsync(factory.Services, reminder.Id);
            Assert.True(
                pending.Status == OutboxMessageStatus.Pending,
                $"Status: {pending.Status}. {string.Join(" ", logger.Errors)}"
            );
            Assert.Equal(1, pending.AttemptCount);
            Assert.Contains("usendit_http_429", pending.LastError);
            Assert.Single(sms.Sent);
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.False(await db.Set<SendQuotaUsage>().AnyAsync(x => x.MessageId == reminder.Id));
        }

        private sealed class CompletionUpdateFailure(bool duringUpdate, string sqlState)
            : DbCommandInterceptor
        {
            private bool matchedUpdate;
            private DbTransaction? pendingCommit;
            public Guid MessageId { get; set; }

            public bool ShouldFailCommit(DbTransaction transaction)
            {
                if (!ReferenceEquals(transaction, pendingCommit))
                {
                    return false;
                }

                pendingCommit = null;
                return true;
            }

            public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<int> result,
                CancellationToken cancellationToken = default
            )
            {
                if (
                    !matchedUpdate
                    && command.CommandText.Contains("UPDATE communications.outbox_messages")
                    && command.CommandText.Contains("LastError")
                    && command.Parameters.Cast<DbParameter>().Any(x => Equals(x.Value, MessageId))
                    && command.Transaction is { } transaction
                )
                {
                    matchedUpdate = true;
                    if (duringUpdate)
                    {
                        throw Conflict(sqlState);
                    }

                    pendingCommit = transaction;
                }

                return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
            }
        }

        private sealed class CompletionCommitFailure(CompletionUpdateFailure update, string sqlState)
            : DbTransactionInterceptor
        {
            public override ValueTask<InterceptionResult> TransactionCommittingAsync(
                DbTransaction transaction,
                TransactionEventData eventData,
                InterceptionResult result,
                CancellationToken cancellationToken = default
            )
            {
                if (update.ShouldFailCommit(transaction))
                {
                    throw Conflict(sqlState);
                }

                return base.TransactionCommittingAsync(transaction, eventData, result, cancellationToken);
            }
        }

        private static PostgresException Conflict(string sqlState)
        {
            return new PostgresException("Injected transaction conflict", "ERROR", "ERROR", sqlState);
        }
    }
}
