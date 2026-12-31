using System.Threading.Channels;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Communications;
using GabineteFlow.Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace GabineteFlow.Application.Tests;

public sealed class BackgroundWorkerTests
{
    public static TheoryData<string, int, int> Workers =>
        new()
        {
            { "DataRetention", 60, 21600 },
            { "OutboxRetention", 60, 21600 },
            { "PlatformErrorRetention", 60, 21600 },
            { "BirthdayDispatcher", 60, 900 },
            { "ReminderRecovery", 60, 900 },
            { "SmsBalanceMonitor", 120, 3600 },
            { "XdCustomerImport", 900, 900 },
            { "OnlineRequestExpiry", 0, 60 },
            { "OutboxProcessor", 0, 5 },
        };

    [Theory]
    [MemberData(nameof(Workers))]
    public async Task Cycle_recovers_from_timeout_and_exception_then_stops_on_host_cancellation(
        string name,
        int initialSeconds,
        int intervalSeconds
    )
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var clock = new ManualClock();
        var settings = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Retention:IntervalHours"] = "0",
                    ["Communications:PollIntervalSeconds"] = "2147483647",
                    ["Communications:ReminderRecoveryMinutes"] = "2147483647",
                    ["Xd:CustomerImportMinutes"] = "bad value",
                }
            )
            .Build();
        var scopes = new Mock<IServiceScopeFactory>();
        var logs = new List<LogEntry>();
        using var worker = CreateWorker(name, scopes.Object, settings, clock, logs);
        var startedCycles = Channel.CreateUnbounded<int>();
        var calls = 0;
        scopes
            .Setup(x => x.CreateScope())
            .Returns(() =>
            {
                var cycle = Interlocked.Increment(ref calls);
                startedCycles.Writer.TryWrite(cycle);
                switch (cycle)
                {
                    case 1:
                        throw new TaskCanceledException("synthetic@example.invalid");
                    case 2:
                        throw new InvalidOperationException(
                            "synthetic@example.invalid",
                            new Exception("Rua do Teste 777")
                        );
                    default:
                        _ = worker.StopAsync(deadline.Token);
                        throw new OperationCanceledException("host shutdown");
                }
            });

        var periodic = name == "XdCustomerImport";
        await worker.StartAsync(deadline.Token);
        if (initialSeconds > 0)
        {
            await clock.AdvanceAsync(initialSeconds, periodic, deadline.Token);
        }

        Assert.Equal(1, await startedCycles.Reader.ReadAsync(deadline.Token));
        await clock.AdvanceAsync(intervalSeconds, periodic, deadline.Token);
        Assert.Equal(2, await startedCycles.Reader.ReadAsync(deadline.Token));
        await clock.AdvanceAsync(intervalSeconds, periodic, deadline.Token);
        await worker.ExecuteTask!.WaitAsync(deadline.Token);

        Assert.Equal(3, calls);
        Assert.Single(
            logs,
            x =>
                x.Fields.Any(f =>
                    f.Key == "ErrorType" && f.Value!.ToString()!.Contains("TaskCanceledException")
                )
        );
        Assert.Single(
            logs,
            x =>
                x.Fields.Any(f =>
                    f.Key == "ErrorType" && f.Value!.ToString()!.Contains("InvalidOperationException")
                )
        );
        Assert.DoesNotContain(
            logs,
            x => x.Fields.Any(f => f.Key == "ErrorType" && Equals(f.Value, "OperationCanceledException"))
        );
        Assert.All(
            logs,
            x =>
            {
                Assert.Null(x.Exception);
                Assert.DoesNotContain("synthetic@example.invalid", x.Message);
                Assert.DoesNotContain("Rua do Teste 777", x.Message);
            }
        );
    }

    [Fact]
    public async Task Reminder_recovery_keeps_retrying_when_error_logging_is_disabled()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var clock = new ManualClock();
        var logs = new List<LogEntry>();
        var scopes = new Mock<IServiceScopeFactory>();
        scopes.Setup(x => x.CreateScope()).Throws<InvalidOperationException>();
        using var worker = new ReminderRecovery(
            scopes.Object,
            Mock.Of<IDeliveryGate>(x => x.SendingEnabled),
            new ConfigurationBuilder().Build(),
            clock,
            new Capture<ReminderRecovery>(logs, errorEnabled: false)
        );

        await worker.StartAsync(deadline.Token);
        await clock.AdvanceAsync(60, periodic: false, deadline.Token);
        await clock.AdvanceAsync(900, periodic: false, deadline.Token);
        // Wait for the second cycle to schedule its next retry before stopping the worker.
        await clock.AdvanceAsync(900, periodic: false, deadline.Token);
        await worker.StopAsync(deadline.Token);

        scopes.Verify(x => x.CreateScope(), Times.AtLeast(2));
        Assert.Empty(logs);
    }

    private static BackgroundService CreateWorker(
        string name,
        IServiceScopeFactory scopes,
        IConfiguration settings,
        TimeProvider clock,
        List<LogEntry> logs
    )
    {
        var gate = Mock.Of<IDeliveryGate>(x => x.SendingEnabled);
        var sms = new Mock<ISmsGateway>();
        sms.As<ISmsBalanceReader>();
        return name switch
        {
            "DataRetention" => new DataRetentionService(
                scopes,
                settings,
                clock,
                new Capture<DataRetentionService>(logs)
            ),
            "OutboxRetention" => new OutboxRetention(
                scopes,
                settings,
                clock,
                new Capture<OutboxRetention>(logs)
            ),
            "PlatformErrorRetention" => new PlatformErrorRetentionService(
                scopes,
                settings,
                clock,
                new Capture<PlatformErrorRetentionService>(logs)
            ),
            "BirthdayDispatcher" => new BirthdayDispatcher(
                scopes,
                clock,
                new Capture<BirthdayDispatcher>(logs)
            ),
            "ReminderRecovery" => new ReminderRecovery(
                scopes,
                gate,
                settings,
                clock,
                new Capture<ReminderRecovery>(logs)
            ),
            "SmsBalanceMonitor" => new SmsBalanceMonitor(
                scopes,
                new SmsBalanceRefresh(
                    scopes,
                    new SmsAccountConfiguration(settings, false),
                    new DeliveryConfiguration(settings),
                    sms.Object,
                    clock,
                    NullLogger<SmsBalanceRefresh>.Instance
                ),
                clock,
                new Capture<SmsBalanceMonitor>(logs)
            ),
            "XdCustomerImport" => new XdCustomerImportService(
                scopes,
                NullLoggerFactory.Instance,
                clock,
                settings,
                new Capture<XdCustomerImportService>(logs)
            ),
            "OnlineRequestExpiry" => new OnlineRequestExpiryService(
                scopes,
                clock,
                new Capture<OnlineRequestExpiryService>(logs)
            ),
            "OutboxProcessor" => new OutboxProcessor(
                scopes,
                gate,
                clock,
                settings,
                new Capture<OutboxProcessor>(logs)
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
    }

    private sealed record LogEntry(
        string Message,
        Exception? Exception,
        IReadOnlyList<KeyValuePair<string, object?>> Fields
    );

    private sealed class Capture<T>(List<LogEntry> entries, bool errorEnabled = true) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return logLevel != LogLevel.Error || errorEnabled;
        }

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        )
        {
            entries.Add(
                new LogEntry(
                    formatter(state, exception),
                    exception,
                    Assert.IsType<IReadOnlyList<KeyValuePair<string, object?>>>(state, exactMatch: false)
                )
            );
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        private readonly Channel<(TimeSpan Due, TimeSpan Period, Action Fire)> timers =
            Channel.CreateUnbounded<(TimeSpan, TimeSpan, Action)>();

        public override ITimer CreateTimer(
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period
        )
        {
            timers.Writer.TryWrite((dueTime, period, () => callback(state)));
            return Mock.Of<ITimer>();
        }

        public async Task AdvanceAsync(int seconds, bool periodic, CancellationToken ct)
        {
            var timer = await timers.Reader.ReadAsync(ct);
            var interval = TimeSpan.FromSeconds(seconds);
            Assert.Equal(interval, timer.Due);
            Assert.Equal(periodic ? interval : Timeout.InfiniteTimeSpan, timer.Period);
            timer.Fire();
            if (periodic)
            {
                timers.Writer.TryWrite((timer.Period, timer.Period, timer.Fire));
            }
        }
    }
}
