using GabineteFlow.Admin.Core.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Admin.Core.Services;

/// <summary>Only the Admin host purges platform errors; the clinic API keeps its insert-only permission.</summary>
public sealed class PlatformErrorRetentionService(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<PlatformErrorRetentionService> logger
) : BackgroundService
{
    private const int Batch = 5000;

    public int RetentionDays => Positive("Retention:PlatformErrorDays", 90);

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AdminDbContext>();
        var cutoff = clock.GetUtcNow().AddDays(-RetentionDays);
        var total = 0;
        int removed;
        do
        {
            removed = await db
                .PlatformErrors.Where(x => x.CreatedAt < cutoff)
                .OrderBy(x => x.CreatedAt)
                .ThenBy(x => x.Id)
                .Take(Batch)
                .ExecuteDeleteAsync(ct);
            total += removed;
        } while (removed == Batch);
        return total;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Retention:Enabled", true))
            return;
        var interval = TimeSpan.FromHours(Positive("Retention:IntervalHours", 6));
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), clock, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var removed = await RunOnceAsync(stoppingToken);
                    if (removed > 0)
                        logger.LogInformation(
                            "Retenção: {Count} erros antigos da plataforma removidos.",
                            removed
                        );
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(
                        "Retenção de erros falhou ({ErrorType}); nova tentativa no próximo ciclo.",
                        ex.GetType().Name
                    );
                }
                await Task.Delay(interval, clock, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private int Positive(string key, int fallback) =>
        int.TryParse(configuration[key], out var value) && value > 0 ? value : fallback;
}
