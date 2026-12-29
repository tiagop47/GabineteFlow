using GabineteFlow.Infrastructure.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Infrastructure.Services;

/// <summary>Cancels unverified requests after their deadline without sending patient notifications.</summary>
public sealed class OnlineRequestExpiryService(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<OnlineRequestExpiryService> logger
) : BackgroundService
{
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await OnlineBookingRepository.ExpireAsync(db, null, clock.GetUtcNow(), ct);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunOnceAsync(stoppingToken);
                }
                catch (Exception ex)
                    when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning("Falhou a expiração de pedidos online: {ErrorType}", ex.GetType().Name);
                }

                await Task.Delay(TimeSpan.FromMinutes(1), clock, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
