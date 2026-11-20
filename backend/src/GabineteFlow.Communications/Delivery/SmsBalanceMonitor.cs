using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Communications;

/// <summary>Reads the balance a provider holds for the account, without sending anything.</summary>
internal interface ISmsBalanceReader
{
    /// <returns>The credits, or the reason they could not be read. Never a guess.</returns>
    Task<(int? Credits, string? Error)> ReadBalanceAsync(CancellationToken ct);
}

/// <summary>
/// Keeps the last known provider balance per organization, so that screens never call the provider and a
/// failed reading keeps the last value with its date instead of showing a false zero.
/// </summary>
internal sealed class SmsBalanceMonitor(
    IServiceScopeFactory scopes,
    SmsAccountConfiguration accounts,
    DeliveryConfiguration delivery,
    ISmsGateway gateway,
    TimeProvider clock,
    ILogger<SmsBalanceMonitor> logger
) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(2), clock, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunOnceAsync(stoppingToken);
                }
                catch (Exception ex)
                    when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    logger.LogError("SMS balance check failed ({ErrorType}).", ex.GetType().Name);
                }
                await Task.Delay(Interval, clock, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    /// <returns>How many organizations got a new reading.</returns>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        if (gateway is not ISmsBalanceReader reader)
            return 0;
        List<Guid> organizations;
        await using (var scope = scopes.CreateAsyncScope())
            organizations = await scope
                .ServiceProvider.GetRequiredService<ICommunicationsDatabase>()
                .Context.Set<ClinicOrganization>()
                .AsNoTracking()
                .Select(x => x.OrganizationId)
                .Distinct()
                .ToListAsync(ct);

        var read = 0;
        foreach (var organization in organizations)
        {
            try
            {
                if (await CheckAsync(reader, organization, ct))
                    read++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(
                    "SMS balance check failed for one organization ({ErrorType}).",
                    ex.GetType().Name
                );
            }
        }
        return read;
    }

    private async Task<bool> CheckAsync(ISmsBalanceReader reader, Guid organization, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var settings = await (
            services.GetService<ISmsAccountSource>()?.LoadAsync(organization, ct)
            ?? Task.FromResult<IReadOnlyDictionary<string, string?>?>(null)
        );
        using var account = accounts.Begin(settings);
        // Only a real provider account has a balance to read; internal credits are already known.
        if (!accounts.ProviderBalance || !delivery.Sms.Ready)
            return false;

        var (credits, error) = await reader.ReadBalanceAsync(ct);
        var db = services.GetRequiredService<ICommunicationsDatabase>().Context;
        var now = clock.GetUtcNow();
        // Conditional upsert prevents 23505 on first reading across instances and never overwrites a newer reading.
        if (credits is int value)
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO communications.sms_balance_readings
                    ("OrganizationId", "Credits", "ReadAt", "CheckedAt", "LastError")
                VALUES ({organization}, {value}, {now}, {now}, NULL)
                ON CONFLICT ("OrganizationId") DO UPDATE SET
                    "Credits" = EXCLUDED."Credits",
                    "ReadAt" = EXCLUDED."ReadAt",
                    "CheckedAt" = EXCLUDED."CheckedAt",
                    "LastError" = NULL
                WHERE communications.sms_balance_readings."CheckedAt" < EXCLUDED."CheckedAt"
                """,
                ct
            );
            return true;
        }

        var failure = error ?? "unknown";
        if (failure.Length > 200)
            failure = failure[..200];
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO communications.sms_balance_readings
                ("OrganizationId", "Credits", "ReadAt", "CheckedAt", "LastError")
            VALUES ({organization}, NULL, NULL, {now}, {failure})
            ON CONFLICT ("OrganizationId") DO UPDATE SET
                "CheckedAt" = EXCLUDED."CheckedAt",
                "LastError" = EXCLUDED."LastError"
            WHERE communications.sms_balance_readings."CheckedAt" < EXCLUDED."CheckedAt"
            """,
            ct
        );
        return false;
    }
}
