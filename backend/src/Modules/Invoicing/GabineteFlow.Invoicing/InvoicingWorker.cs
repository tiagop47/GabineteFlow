using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Invoicing;

internal sealed partial class InvoicingWorker(
    IServiceScopeFactory scopes,
    InvoicingWakeup wakeup,
    ILogger<InvoicingWorker> logger
) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (
                    await scope
                        .ServiceProvider.GetRequiredService<FiscalProcessor>()
                        .ProcessOneAsync(stoppingToken)
                )
                {
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                ProcessingFailed(logger, ex.GetType().Name);
            }

            await wakeup.WaitAsync(stoppingToken);
        }
    }

    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Warning,
        Message = "Fiscal processor failed with {ErrorType}."
    )]
    private static partial void ProcessingFailed(ILogger logger, string errorType);
}
