using System.Threading.Channels;
using GabineteFlow.Communications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Moq;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class CommunicationsDispatchTests
{
    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Successful_reminder_recovery_logs_only_when_information_is_enabled(
        bool informationEnabled
    )
    {
        var gate = new SwitchGate();
        var (factory, _, appointment) = await BookedAsync(
            new FakeSms(),
            "+351912000445",
            services =>
            {
                services.RemoveAll<IDeliveryGate>();
                services.AddSingleton<IDeliveryGate>(gate);
            }
        );
        await using var ownedFactory = factory;
        Assert.Empty(await MessagesAsync(appointment));

        var services = factory.Services;
        var clock = new RecoveryCycleClock(services.GetRequiredService<TimeProvider>().GetUtcNow());
        var logger = new RecoveryCycleLogger(informationEnabled);
        using var recovery = new ReminderRecovery(
            services.GetRequiredService<IServiceScopeFactory>(),
            gate,
            services.GetRequiredService<IConfiguration>(),
            clock,
            logger
        );

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        gate.Open = true;
        await recovery.StartAsync(deadline.Token);
        try
        {
            var start = await clock.Timers.Reader.ReadAsync(deadline.Token);
            Assert.Equal(TimeSpan.FromMinutes(1), start.Due);
            clock.Fire(start);
            // The interval timer is registered after the pass and its log call return.
            await clock.Timers.Reader.ReadAsync(deadline.Token);
        }
        finally
        {
            await recovery.StopAsync(deadline.Token);
        }

        Assert.Equal(["appointment.reminder:Pending"], await MessagesAsync(appointment));
        Assert.DoesNotContain(logger.Entries, entry => entry.Level == LogLevel.Error);
        var information = logger.Entries.Where(entry => entry.Level == LogLevel.Information);
        if (informationEnabled)
        {
            Assert.StartsWith("Lembretes recuperados: ", Assert.Single(information).Message);
        }
        else
        {
            Assert.Empty(information);
        }
    }

    private sealed class RecoveryCycleClock(DateTimeOffset now) : TimeProvider
    {
        public Channel<(TimeSpan Due, Action Callback)> Timers { get; } =
            Channel.CreateUnbounded<(TimeSpan, Action)>();

        public override DateTimeOffset GetUtcNow() => now;

        public override ITimer CreateTimer(
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period
        )
        {
            Timers.Writer.TryWrite((dueTime, () => callback(state)));
            return Mock.Of<ITimer>();
        }

        public void Fire((TimeSpan Due, Action Callback) timer)
        {
            now += timer.Due;
            timer.Callback();
        }
    }

    private sealed class RecoveryCycleLogger(bool informationEnabled) : ILogger<ReminderRecovery>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.Information || informationEnabled;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        )
        {
            Entries.Add((logLevel, formatter(state, exception)));
        }
    }
}
