using System.Collections.Concurrent;
using System.Threading.Channels;
using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Communications;

/// <summary>Reads the balance a provider holds for the account, without sending anything.</summary>
internal interface ISmsBalanceReader
{
    Task<(int? Credits, string? Error)> ReadBalanceAsync(CancellationToken ct);
}

internal sealed class SmsBalanceMonitor(
    IServiceScopeFactory scopes,
    SmsBalanceRefresh refresh,
    TimeProvider clock,
    ILogger<SmsBalanceMonitor> logger
) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);
    private readonly ConcurrentDictionary<Guid, byte> pending = new();
    private readonly Channel<bool> scheduled = Channel.CreateBounded<bool>(1);

    public void Schedule(Guid organization)
    {
        if (pending.TryAdd(organization, 0))
        {
            scheduled.Writer.TryWrite(true);
        }
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        return Task.WhenAll(MonitorBalancesAsync(stoppingToken), RefreshAfterSendingAsync(stoppingToken));
    }

    private async Task MonitorBalancesAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(2), clock, ct);
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await RunOnceAsync(ct);
                }
                catch (Exception ex)
                    when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    logger.LogError("SMS balance check failed ({ErrorType}).", ex.GetType().Name);
                }

                await Task.Delay(Interval, clock, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task RefreshAfterSendingAsync(CancellationToken ct)
    {
        try
        {
            while (await scheduled.Reader.WaitToReadAsync(ct))
            {
                scheduled.Reader.TryRead(out _);
                while (!pending.IsEmpty)
                {
                    await RefreshScheduledAsync(ct);
                    if (!pending.IsEmpty)
                    {
                        await Task.Delay(SmsBalanceRefresh.MinimumInterval, clock, ct);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    internal async Task RefreshScheduledAsync(CancellationToken ct)
    {
        foreach (var organization in pending.Keys)
        {
            // A batch that finishes during a reading leaves its own request pending.
            if (pending.TryRemove(organization, out _) && await RefreshOrganizationAsync(organization, ct))
            {
                pending.TryAdd(organization, 0);
            }
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        List<Guid> organizations;
        await using (var scope = scopes.CreateAsyncScope())
        {
            organizations = await scope
                .ServiceProvider.GetRequiredService<ICommunicationsDatabase>()
                .Context.Set<ClinicOrganization>()
                .AsNoTracking()
                .Select(x => x.OrganizationId)
                .Distinct()
                .ToListAsync(ct);
        }

        foreach (var organization in organizations)
        {
            await RefreshOrganizationAsync(organization, ct);
        }
    }

    /// <returns>Whether a queued balance check should be retried on the next tick.</returns>
    private async Task<bool> RefreshOrganizationAsync(Guid organization, CancellationToken ct)
    {
        try
        {
            var (_, deferred) = await refresh.RefreshAsync(organization, ct);
            return deferred;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(
                "SMS balance check failed for {OrganizationId} ({ErrorType}).",
                organization,
                ex.GetType().Name
            );
            return true;
        }
    }
}
