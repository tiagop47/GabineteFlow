using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Integrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Infrastructure.Services;

/// <summary>
///     Keeps XD customers flowing in while the XD is reachable, so that patient search never has to wait for
///     it. A clinic without XD does nothing here, and a failure in one clinic only waits for the next run.
/// </summary>
public sealed class XdCustomerImportService(
    IServiceScopeFactory scopes,
    ILoggerFactory logs,
    TimeProvider clock,
    IConfiguration configuration,
    ILogger<XdCustomerImportService> logger
) : BackgroundService
{
    public const string Actor = "xd-auto-import";

    /// <returns>How many clinics completed an import.</returns>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        List<(Guid ClinicId, Guid OrganizationId)> clinics;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var rows = await scope
                .ServiceProvider.GetRequiredService<ApplicationDbContext>()
                .ClinicOrganizations.AsNoTracking()
                .Select(x => new { x.ClinicId, x.OrganizationId })
                .ToListAsync(ct);
            clinics = rows.Select(x => (x.ClinicId, x.OrganizationId)).ToList();
        }

        var imported = 0;
        foreach (var (clinic, organization) in clinics)
        {
            try
            {
                if (await ImportClinicAsync(clinic, organization, ct))
                {
                    imported++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning("Falhou a importação automática do XD: {ErrorType}", ex.GetType().Name);
            }
        }

        return imported;
    }

    private async Task<bool> ImportClinicAsync(Guid clinic, Guid organization, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        if (
            !await services
                .GetRequiredService<IOrganizationModules>()
                .HasModuleAsync(organization, "XdSync", ct)
        )
        {
            return false;
        }

        var context = new ClinicContext(clinic, Actor);
        var xd = new EstablishmentXdService(
            context,
            scopes,
            logs,
            logs.CreateLogger<EstablishmentXdService>()
        );
        if (!xd.Capabilities.CustomerRead)
        {
            return false;
        }

        var store = services.GetRequiredService<IWorkspaceCatalogRepository>();
        var links = services.GetRequiredService<IXdCustomerLinkRepository>();
        // The first import is a person's decision, after seeing the preview: until a record is linked, wait.
        if ((await links.GetLinkedCustomerIdsAsync(clinic, xd.ConnectionId, ct)).Count == 0)
        {
            return false;
        }

        var sync = new XdCustomerSyncApplicationService(store, links, xd, clock);
        return await TrySyncAsync(() => sync.SyncAllXdCustomersAsync(context, ct));
    }

    internal static async Task<bool> TrySyncAsync(Func<Task> sync)
    {
        try
        {
            await sync();
            return true;
        }
        catch (Exception ex) when (ex is ConflictException or StaleVersionException)
        {
            // Another manual or automatic sync already holds the lease or concurrently updated contact state.
            return false;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var configuredMinutes = configuration["Xd:CustomerImportMinutes"];
        var parsed = int.TryParse(configuredMinutes, out var minutes);
        if (parsed && minutes <= 0)
        {
            return; // Explicitly disabled.
        }

        if (!parsed || minutes > 71582)
        {
            minutes = 15;
            if (configuredMinutes is not null)
            {
                logger.LogWarning("Xd:CustomerImportMinutes invalid; using {Minutes} minutes.", minutes);
            }
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(minutes), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await RunOnceAsync(stoppingToken);
                }
                catch (Exception ex)
                    when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    // Reading the clinics can fail too (database restart): an unhandled error here stops the host.
                    logger.LogWarning(
                        "Falhou a importação automática do XD: {ErrorType}; nova tentativa no próximo ciclo.",
                        ex.GetType().Name
                    );
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
