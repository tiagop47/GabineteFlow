using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Infrastructure.Access;
using GabineteFlow.Infrastructure.Integrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Infrastructure.Services;

/// <summary>
/// Keeps XD customers flowing in while the XD is reachable, so that patient search never has to wait for
/// it. A clinic without XD does nothing here, and a failure in one clinic only waits for the next run.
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
            using var system = scope
                .ServiceProvider.GetRequiredService<OrganizationDataScope>()
                .BeginSystem();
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
                    imported++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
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
        using var tenant = services
            .GetRequiredService<OrganizationDataScope>()
            .BeginOrganization(organization);
        if (
            !await services
                .GetRequiredService<IOrganizationModules>()
                .HasModuleAsync(organization, "XdSync", ct)
        )
            return false;
        var context = new ClinicContext(clinic, Actor);
        var xd = new EstablishmentXdService(
            context,
            scopes,
            logs,
            logs.CreateLogger<EstablishmentXdService>()
        );
        if (!xd.Capabilities.CustomerRead)
            return false;
        var application = new ClinicApplication(services.GetRequiredService<IClinicRepository>(), xd, clock);
        await application.SyncAllXdCustomersAsync(context, ct);
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var minutes = configuration.GetValue("Xd:CustomerImportMinutes", 15);
        if (minutes <= 0)
            return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(minutes), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await RunOnceAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
