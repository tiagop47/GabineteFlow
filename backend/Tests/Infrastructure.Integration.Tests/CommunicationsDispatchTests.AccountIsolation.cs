using System.Data.Common;
using GabineteFlow.Communications;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class CommunicationsDispatchTests
{
    public sealed partial class RetryTests
    {
        private static readonly string?[] BlankCredentials = ["", "", ""];

        [PostgresFact]
        public async Task An_unreadable_sms_account_blanks_platform_credentials_during_reminder_validation()
        {
            var account = new FailingSmsAccountSource();
            var observer = new ActiveSmsCredentials();
            var (factory, sms, clock, _, reminder) = await ReminderDueAsync(
                "+351912000475",
                services =>
                {
                    services.AddSingleton<ISmsAccountSource>(account);
                    services.ConfigureDbContext<ApplicationDbContext>(options =>
                        options.AddInterceptors(observer)
                    );
                },
                new Dictionary<string, string>
                {
                    ["USendit:Username"] = "platform-user",
                    ["USendit:Password"] = "platform-password",
                    ["USendit:Sender"] = "platform-sender",
                }
            );
            await using var ownedFactory = factory;
            observer.Configuration = factory.Services.GetRequiredService<SmsAccountConfiguration>();
            account.Failing = true;

            using var worker = NewWorker(factory.Services, clock);
            Assert.Equal(1, await worker.ProcessBatchAsync(default));

            Assert.Equal(BlankCredentials, observer.Credentials);
            Assert.Empty(sms.Sent);
            Assert.Equal(
                OutboxMessageStatus.Pending,
                (await ReadSmsAsync(factory.Services, reminder.Id)).Status
            );
            Assert.Equal("platform-user", observer.Configuration["USendit:Username"]);
        }

        private sealed class ActiveSmsCredentials : DbCommandInterceptor
        {
            public SmsAccountConfiguration? Configuration { get; set; }
            public string?[]? Credentials { get; private set; }

            public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<DbDataReader> result,
                CancellationToken cancellationToken = default
            )
            {
                if (
                    Configuration is { } configuration
                    && command.CommandText.Contains("communications.\"CommunicationSettings\"")
                )
                {
                    Credentials =
                    [
                        configuration["USendit:Username"],
                        configuration["USendit:Password"],
                        configuration["USendit:Sender"],
                    ];
                }

                return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
            }
        }
    }
}
