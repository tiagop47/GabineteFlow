using GabineteFlow.Communications;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed partial class CommunicationsConcurrencyTests
{
    [PostgresFact]
    public async Task SmsBalance_logs_only_internal_provider_failure_codes()
    {
        var company = Guid.NewGuid();
        var now = new DateTimeOffset(2031, 6, 1, 10, 0, 0, TimeSpan.Zero);
        var clock = new StaticClock(now);
        var log = new BalanceLog();
        var sms = new ControllableSmsGateway
        {
            OnReadBalanceAsync = _ =>
                Task.FromResult<(int?, string?)>((null, "usendit_authentication_refused")),
        };
        await using var host = CreateBalanceHost(sms, clock, logger: log);
        var refresh = host.Services.GetRequiredService<SmsBalanceRefresh>();
        await refresh.RefreshAsync(company, default);
        var refused = Assert.Single(log.Warnings);
        Assert.Equal(company, refused["OrganizationId"]);
        Assert.Equal("usendit_authentication_refused", refused["ErrorCode"]);

        const string privateText = "usendit_http_synthetic@example.invalid";
        sms.OnReadBalanceAsync = _ => Task.FromResult<(int?, string?)>((null, privateText));
        clock.Set(now.AddMinutes(2));
        await refresh.RefreshAsync(company, default);
        Assert.Equal("balance_unavailable", log.Warnings.Last()["ErrorCode"]);
        Assert.DoesNotContain(
            log.Warnings.SelectMany(entry => entry.Values),
            value => value?.ToString()?.Contains(privateText, StringComparison.Ordinal) == true
        );
    }

    [PostgresFact]
    public async Task Outbox_restore_override_keeps_live_sms_pending_without_contacting_provider()
    {
        var (_, _, _, id, _) = await SeedAppointmentWithReminderAsync("+351912100006", dueNow: true);
        var now = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(1).AddHours(12), TimeSpan.Zero);
        var sent = new List<Guid>();
        var sms = new ControllableSmsGateway
        {
            OnSendAsync = (message, _) =>
            {
                sent.Add(message.MessageId);
                return Task.FromResult(new GatewayResult(DeliveryOutcome.Accepted, "synthetic"));
            },
        };
        await using var host = CreateBalanceHost(
            sms,
            new StaticClock(now),
            mode: "Live",
            deliveryOverride: "Off"
        );

        Assert.Equal(0, await host.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default));
        Assert.Empty(sent);
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var message = await db.Set<OutboxMessage>().SingleAsync(x => x.Id == id);
        Assert.Equal(OutboxMessageStatus.Pending, message.Status);
        Assert.Equal(0, message.AttemptCount);
    }

    [PostgresFact]
    public async Task SmsBalance_reconfigured_account_starts_unknown_and_failure_does_not_keep_old_credits()
    {
        var (company, clinic, _, _, _) = await SeedAppointmentWithReminderAsync("+351912100006");
        var now = new DateTimeOffset(2031, 6, 1, 10, 0, 0, TimeSpan.Zero);
        var account = new SavedBalanceAccount("Sandbox");
        var sms = new ControllableSmsGateway();
        await using var host = CreateBalanceHost(sms, new StaticClock(now), savedAccount: account);
        var refresh = host.Services.GetRequiredService<SmsBalanceRefresh>();
        Assert.Equal(10, (await refresh.RefreshAsync(company, default)).Balance.SmsCreditsAvailable);

        account.Settings["USendit:AccountRevision"] = "account:2";
        sms.OnReadBalanceAsync = _ =>
            Task.FromResult<(int?, string?)>((null, "usendit_authentication_refused"));
        await using var scope = host.Services.CreateAsyncScope();
        var summary = await scope
            .ServiceProvider.GetRequiredService<ICommunicationsService>()
            .GetSummaryAsync(clinic, default);
        Assert.Equal("desconhecido", summary.SmsBalanceStatus);
        Assert.Null(summary.SmsCreditsAvailable);
        Assert.Null(summary.SmsBalanceCheckedAt);

        var (failed, deferred) = await refresh.RefreshAsync(company, default);
        Assert.False(deferred);
        Assert.Equal("falhou", failed.SmsBalanceStatus);
        Assert.Null(failed.SmsCreditsAvailable);
        Assert.Null(failed.SmsBalanceReadAt);
    }

    [PostgresFact]
    public async Task SmsBalance_discards_response_if_the_account_changes_during_authentication()
    {
        var company = Guid.NewGuid();
        var account = new SavedBalanceAccount("Sandbox");
        var sms = new ControllableSmsGateway
        {
            OnReadBalanceAsync = _ =>
            {
                account.Settings["USendit:AccountRevision"] = "account:2";
                return Task.FromResult<(int?, string?)>((45, null));
            },
        };
        await using var host = CreateBalanceHost(sms, TimeProvider.System, savedAccount: account);
        var refresh = host.Services.GetRequiredService<SmsBalanceRefresh>();

        var (discarded, _) = await refresh.RefreshAsync(company, default);
        Assert.Null(discarded.SmsCreditsAvailable);
        sms.OnReadBalanceAsync = null;
        Assert.Equal(10, (await refresh.RefreshAsync(company, default)).Balance.SmsCreditsAvailable);
    }

    [PostgresFact]
    public async Task SmsBalance_allows_one_first_read_across_hosts_and_enforces_cooldown_from_persisted_check()
    {
        var company = Guid.NewGuid();
        var now = new DateTimeOffset(2031, 6, 1, 10, 0, 0, TimeSpan.Zero);
        var clock = new StaticClock(now);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstReader = new ControllableSmsGateway
        {
            OnReadBalanceAsync = async ct =>
            {
                started.SetResult();
                await release.Task.WaitAsync(ct);
                return (42, null);
            },
        };
        var nextReader = new ControllableSmsGateway
        {
            OnReadBalanceAsync = _ => Task.FromResult<(int?, string?)>((0, null)),
        };
        await using var firstHost = CreateBalanceHost(firstReader, clock);
        await using var nextHost = CreateBalanceHost(nextReader, clock);
        var first = firstHost.Services.GetRequiredService<SmsBalanceRefresh>();
        var next = nextHost.Services.GetRequiredService<SmsBalanceRefresh>();
        var running = first.RefreshAsync(company, default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        try
        {
            var concurrent = await next.RefreshAsync(company, default);
            Assert.True(concurrent.Deferred);
            Assert.True(concurrent.Balance.RefreshInProgress);
            Assert.Equal(now.AddMinutes(2), concurrent.Balance.NextRefreshAt);
            Assert.Null(concurrent.Balance.SmsCreditsAvailable);
            Assert.Equal(0, (await next.RefreshAsync(Guid.NewGuid(), default)).Balance.SmsCreditsAvailable);
        }
        finally
        {
            release.TrySetResult();
        }

        Assert.Equal(42, (await running).Balance.SmsCreditsAvailable);
        clock.Set(now.AddSeconds(119));
        var cooldown = await next.RefreshAsync(company, default);
        Assert.True(cooldown.Deferred);
        Assert.False(cooldown.Balance.RefreshInProgress);
        Assert.Equal(now.AddMinutes(2), cooldown.Balance.NextRefreshAt);
        Assert.Equal(42, cooldown.Balance.SmsCreditsAvailable);
        clock.Set(now.AddMinutes(2));
        var refreshed = (await next.RefreshAsync(company, default)).Balance;
        Assert.Equal(0, refreshed.SmsCreditsAvailable);
        Assert.Equal("ok", refreshed.SmsBalanceStatus);
        Assert.Equal(now.AddMinutes(2), refreshed.SmsBalanceCheckedAt);
    }

    [PostgresFact]
    public async Task SmsBalance_failed_read_preserves_previous_balance_and_only_exposes_safe_message()
    {
        var company = Guid.NewGuid();
        var now = new DateTimeOffset(2031, 6, 1, 10, 0, 0, TimeSpan.Zero);
        var clock = new StaticClock(now);
        var sms = new ControllableSmsGateway();
        await using var host = CreateBalanceHost(sms, clock);
        var refresh = host.Services.GetRequiredService<SmsBalanceRefresh>();
        Assert.Equal(10, (await refresh.RefreshAsync(company, default)).Balance.SmsCreditsAvailable);

        sms.OnReadBalanceAsync = _ => throw new InvalidOperationException("synthetic@example.invalid");
        clock.Set(now.AddMinutes(2));
        var (failed, _) = await refresh.RefreshAsync(company, default);
        Assert.Equal("falhou", failed.SmsBalanceStatus);
        Assert.Equal(10, failed.SmsCreditsAvailable);
        Assert.Equal(now, failed.SmsBalanceReadAt);
        Assert.Equal(now.AddMinutes(2), failed.SmsBalanceCheckedAt);
        Assert.DoesNotContain("synthetic@example.invalid", failed.SmsBalanceMessage);

        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var persisted = await db.Set<SmsBalanceReading>().SingleAsync(x => x.OrganizationId == company);
        Assert.Equal("balance_unavailable", persisted.LastError);
        Assert.Equal(failed, (await refresh.RefreshAsync(company, default)).Balance);
    }

    [PostgresTheory]
    [InlineData(true, "Off")]
    [InlineData(true, null)]
    [InlineData(false, "Sandbox")]
    public async Task SmsBalance_refuses_disabled_missing_or_platform_accounts(bool stored, string? mode)
    {
        var company = Guid.NewGuid();
        var sms = new ControllableSmsGateway();
        await using var host = CreateBalanceHost(sms, TimeProvider.System, stored, mode);
        var refresh = host.Services.GetRequiredService<SmsBalanceRefresh>();

        var (result, _) = await refresh.RefreshAsync(company, default);

        Assert.Null(result.SmsCreditsAvailable);
        Assert.Null(result.SmsBalanceCheckedAt);
        Assert.Equal("desconhecido", result.SmsBalanceStatus);
    }

    [PostgresFact]
    public async Task SmsBalance_timeout_after_caller_disconnect_records_failed_check_without_inventing_zero()
    {
        var company = Guid.NewGuid();
        using var caller = new CancellationTokenSource();
        var sms = new ControllableSmsGateway
        {
            OnReadBalanceAsync = async ct =>
            {
                caller.Cancel();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                throw new InvalidOperationException("The read should time out.");
            },
        };
        await using var host = CreateBalanceHost(sms, TimeProvider.System);
        var refresh = host.Services.GetRequiredService<SmsBalanceRefresh>();
        var (failed, _) = await refresh
            .RefreshAsync(company, caller.Token)
            .WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal("falhou", failed.SmsBalanceStatus);
        Assert.Null(failed.SmsCreditsAvailable);
        Assert.Null(failed.SmsBalanceReadAt);
        Assert.NotNull(failed.SmsBalanceCheckedAt);
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var reading = await db.Set<SmsBalanceReading>().SingleAsync(x => x.OrganizationId == company);
        Assert.Equal("balance_timeout", reading.LastError);
    }

    [PostgresFact]
    public async Task Outbox_accepted_batch_defers_balance_check_and_failed_check_keeps_message_accepted()
    {
        var (company, _, _, id, _) = await SeedAppointmentWithReminderAsync("+351912100006", dueNow: true);
        var now = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(1).AddHours(12), TimeSpan.Zero);
        var clock = new StaticClock(now);
        var sms = new ControllableSmsGateway();
        await using var host = CreateBalanceHost(sms, clock);
        var refresh = host.Services.GetRequiredService<SmsBalanceRefresh>();
        var monitor = host.Services.GetRequiredService<SmsBalanceMonitor>();
        await refresh.RefreshAsync(company, default);
        clock.Set(now.AddMinutes(1));
        sms.OnReadBalanceAsync = _ => Task.FromResult<(int?, string?)>((null, "synthetic@example.invalid"));

        await host.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(default);
        await monitor.RefreshScheduledAsync(default);
        Assert.Equal("ok", (await refresh.RefreshAsync(company, default)).Balance.SmsBalanceStatus);

        clock.Set(now.AddMinutes(2));
        await monitor.RefreshScheduledAsync(default);
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var message = await db.Set<OutboxMessage>().SingleAsync(x => x.Id == id);
        Assert.True(message.Status == OutboxMessageStatus.Accepted, message.LastError);
        var reading = await db.Set<SmsBalanceReading>().SingleAsync(x => x.OrganizationId == company);
        Assert.Equal(now.AddMinutes(2), reading.CheckedAt);
        Assert.Equal(10, reading.Credits);
        Assert.Equal("balance_unavailable", reading.LastError);
    }

    private WebApplicationFactory<Program> CreateBalanceHost(
        ControllableSmsGateway sms,
        TimeProvider clock,
        bool stored = true,
        string? mode = "Sandbox",
        string? deliveryOverride = null,
        SavedBalanceAccount? savedAccount = null,
        ILogger<SmsBalanceRefresh>? logger = null
    )
    {
        return fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                var settings = savedAccount ?? new SavedBalanceAccount(mode);
                var baseline = new ConfigurationBuilder()
                    .AddInMemoryCollection(
                        new Dictionary<string, string?>(new SavedBalanceAccount("Sandbox").Settings)
                        {
                            ["USendit:Username"] = "platform-user",
                            ["GF_DELIVERY_OVERRIDE"] = deliveryOverride,
                            ["Communications:RecipientHashKey"] =
                                "test-only-stable-hmac-key-at-least-32-characters",
                            ["Communications:AllowedRecipients:0"] = "+351912100006",
                        }
                    )
                    .Build();
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(clock);
                services.RemoveAll<ISmsAccountSource>();
                services.AddSingleton<ISmsAccountSource>(settings);
                services.RemoveAll<SmsAccountConfiguration>();
                services.AddSingleton(new SmsAccountConfiguration(baseline, stored, !stored));
                services.RemoveAll<ISmsGateway>();
                services.AddSingleton<ISmsGateway>(sms);
                if (logger is not null)
                {
                    services.AddSingleton(logger);
                }

                services.RemoveAll<ICommunicationsLicensing>();
                services.AddSingleton<ICommunicationsLicensing, AllLicensed>();
            });
        });
    }

    private sealed class BalanceLog : ILogger<SmsBalanceRefresh>
    {
        public List<Dictionary<string, object?>> Warnings { get; } = [];

        public bool IsEnabled(LogLevel logLevel)
        {
            return logLevel == LogLevel.Warning;
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return null;
        }

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        )
        {
            if (IsEnabled(logLevel) && state is IEnumerable<KeyValuePair<string, object?>> properties)
            {
                Warnings.Add(properties.ToDictionary());
            }
        }
    }

    private sealed class SavedBalanceAccount(string? mode) : ISmsAccountSource
    {
        public Dictionary<string, string?> Settings { get; } =
            new()
            {
                ["Communications:Delivery:Mode"] = mode,
                ["USendit:Username"] = "company-user",
                ["USendit:AccountRevision"] = "account:1",
                ["USendit:Password"] = "test-password",
                ["USendit:Sender"] = "Gabinete",
                ["USendit:Endpoint"] =
                    mode == "Live" ? DeliveryConfiguration.UsenditProductionEndpoint : null,
                ["USendit:CreditsPerSegmentPortugal"] = "1",
                ["USendit:CreditsPerSegmentInternational"] = "4",
                ["Communications:Limits:SmsCreditsPerOrganizationPerDay"] = "100",
                ["Communications:Limits:SmsCreditsPlatformPerDay"] = "100",
            };

        public Task<IReadOnlyDictionary<string, string?>?> LoadAsync(
            Guid organizationId,
            CancellationToken ct
        )
        {
            return Task.FromResult<IReadOnlyDictionary<string, string?>?>(
                Settings["Communications:Delivery:Mode"] is null
                    ? null
                    : new Dictionary<string, string?>(Settings)
            );
        }
    }
}
