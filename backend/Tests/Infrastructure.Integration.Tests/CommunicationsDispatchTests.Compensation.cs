using System.Data.Common;
using GabineteFlow.Communications;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class CommunicationsDispatchTests
{
    public sealed partial class RetryTests
    {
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
            sms.Results.Enqueue(new(DeliveryOutcome.NotAttempted, ErrorCode: "usendit_http_429"));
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
            sms.Results.Enqueue(new(DeliveryOutcome.Rejected, ErrorCode: "usendit_http_400"));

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
                    throw new InvalidOperationException(PrivateText, new ArgumentException(PrivateText));
                return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
            }
        }
    }
}
