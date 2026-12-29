using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Commercial;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GabineteFlow.Infrastructure.Integrations;

public sealed class EstablishmentXdService(
    ClinicContext context,
    IServiceScopeFactory scopeFactory,
    ILoggerFactory loggerFactory,
    ILogger<EstablishmentXdService> logger
) : IXdIntegrationService
{
    private IXdIntegrationService? resolvedService;

    public Guid ConnectionId => GetService().ConnectionId;

    public XdCapabilities Capabilities => GetService().Capabilities;

    public async Task<XdArticleCatalog> GetArticleCatalogAsync(CancellationToken ct)
    {
        return await (await GetServiceAsync(ct)).GetArticleCatalogAsync(ct);
    }

    public async Task<XdContactWriteResult> WriteCustomerContactAsync(
        int customerId,
        string customerKey,
        XdContactField field,
        string? expected,
        string value,
        CancellationToken ct
    )
    {
        return await (await GetServiceAsync(ct)).WriteCustomerContactAsync(
            customerId,
            customerKey,
            field,
            expected,
            value,
            ct
        );
    }

    public async Task<IReadOnlyList<XdCustomer>> SearchCustomersAsync(
        string query,
        int afterId,
        CancellationToken ct
    )
    {
        return await (await GetServiceAsync(ct)).SearchCustomersAsync(query, afterId, ct);
    }

    public async Task<IReadOnlyList<XdCustomer>> GetAllCustomersAsync(CancellationToken ct)
    {
        return await (await GetServiceAsync(ct)).GetAllCustomersAsync(ct);
    }

    public async Task<XdCustomer?> GetCustomerAsync(int id, CancellationToken ct)
    {
        return await (await GetServiceAsync(ct)).GetCustomerAsync(id, ct);
    }

    public async Task<IReadOnlyList<XdCustomerBirthday>> GetCustomerBirthdaysAsync(
        IReadOnlyCollection<string> customerKeys,
        CancellationToken ct
    )
    {
        ct.ThrowIfCancellationRequested();
        IXdIntegrationService xd;
        try
        {
            xd = await ResolveServiceAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ct.ThrowIfCancellationRequested();
            // The birthday worker must retry an unavailable configuration lookup.
            LogResolutionFailure(ex);
            throw new XdUnavailableException();
        }

        return await xd.GetCustomerBirthdaysAsync(customerKeys, ct);
    }

    public async Task<IReadOnlyList<XdMethodTotal>> GetDailyTotalsAsync(DateOnly date, CancellationToken ct)
    {
        return await (await GetServiceAsync(ct)).GetDailyTotalsAsync(date, ct);
    }

    public async Task<IReadOnlyList<XdEmployee>> GetEmployeesAsync(CancellationToken ct)
    {
        return await (await GetServiceAsync(ct)).GetEmployeesAsync(ct);
    }

    public async Task<IReadOnlyList<XdEmployeeDailyTotal>> GetDailyTotalsByEmployeeAsync(
        DateOnly date,
        CancellationToken ct
    )
    {
        return await (await GetServiceAsync(ct)).GetDailyTotalsByEmployeeAsync(date, ct);
    }

    public async Task<IReadOnlyList<XdBilledDay>> GetBilledDaysAsync(
        IReadOnlyCollection<string> customerKeys,
        DateOnly from,
        DateOnly to,
        CancellationToken ct
    )
    {
        return await (await GetServiceAsync(ct)).GetBilledDaysAsync(customerKeys, from, to, ct);
    }

    private IXdIntegrationService GetService()
    {
        try
        {
            return ResolveService();
        }
        catch (Exception ex)
        {
            // Do not cache transient resolution failures as unconfigured for the rest of the scope.
            LogResolutionFailure(ex);
            return new UnavailableXdService();
        }
    }

    private async Task<IXdIntegrationService> GetServiceAsync(CancellationToken ct)
    {
        try
        {
            return await ResolveServiceAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Do not cache transient resolution failures as unconfigured for the rest of the scope.
            LogResolutionFailure(ex);
            return new UnavailableXdService();
        }
    }

    private IQueryable<IntegrationConnection> QueryIntegration(AdminDbContext adminDb)
    {
        return from map in adminDb.EstablishmentIntegrations
            join conn in adminDb.IntegrationConnections on map.IntegrationConnectionId equals conn.Id
            join establishment in adminDb.Establishments on map.EstablishmentId equals establishment.Id
            where
                map.EstablishmentId == context.ClinicId
                && conn.Provider == IntegrationProvider.Xd
                && conn.Status != "Archived"
                && conn.OrganizationId == establishment.OrganizationId
                && establishment.Active
            select conn;
    }

    private IXdIntegrationService BuildAdapter(
        IntegrationConnection integration,
        IntegrationSecretProtection secretProtection
    )
    {
        var config =
            IntegrationConfigSerializer.DeserializeXd(
                integration.EncryptedConfiguration,
                integration.OrganizationId,
                secretProtection
            ) ?? throw new InvalidOperationException("Stored XD configuration is unreadable.");
        if (string.IsNullOrWhiteSpace(config.Host) || string.IsNullOrWhiteSpace(config.User))
        {
            return resolvedService = new UnavailableXdService();
        }

        var xdOpts = new XdOptions
        {
            ConnectionId = integration.Id.ToString(),
            Host = config.Host,
            Port = config.Port,
            Database = config.Database,
            User = config.User,
            Password = config.Password,
            CustomerEntityType = config.CustomerEntityType.ToString(),
            ContactWriteEnabled = config.ContactWriteEnabled,
        };
        return resolvedService = new XdReadAdapter(
            Options.Create(xdOpts),
            loggerFactory.CreateLogger<XdReadAdapter>()
        );
    }

    private IXdIntegrationService ResolveService()
    {
        if (resolvedService is not null)
        {
            return resolvedService;
        }

        if (context.ClinicId == Guid.Empty)
        {
            return resolvedService = new UnavailableXdService();
        }

        using var scope = scopeFactory.CreateScope();
        var adminDb = scope.ServiceProvider.GetService<AdminDbContext>();
        var integration = adminDb is null ? null : QueryIntegration(adminDb).FirstOrDefault();

        if (integration is null)
        {
            return resolvedService = new UnavailableXdService();
        }

        var modules = scope.ServiceProvider.GetService<IOrganizationModules>();
        if (
            modules is null
            || !modules
                .HasModuleAsync(integration.OrganizationId, ModuleCatalog.XdSync, CancellationToken.None)
                .GetAwaiter()
                .GetResult()
        )
        {
            return resolvedService = new UnavailableXdService();
        }

        return BuildAdapter(
            integration,
            scope.ServiceProvider.GetRequiredService<IntegrationSecretProtection>()
        );
    }

    private async Task<IXdIntegrationService> ResolveServiceAsync(CancellationToken ct)
    {
        if (resolvedService is not null)
        {
            return resolvedService;
        }

        if (context.ClinicId == Guid.Empty)
        {
            return resolvedService = new UnavailableXdService();
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var adminDb = scope.ServiceProvider.GetService<AdminDbContext>();
        var integration = adminDb is null ? null : await QueryIntegration(adminDb).FirstOrDefaultAsync(ct);

        if (integration is null)
        {
            return resolvedService = new UnavailableXdService();
        }

        var modules = scope.ServiceProvider.GetService<IOrganizationModules>();
        if (
            modules is null
            || !await modules.HasModuleAsync(integration.OrganizationId, ModuleCatalog.XdSync, ct)
        )
        {
            return resolvedService = new UnavailableXdService();
        }

        return BuildAdapter(
            integration,
            scope.ServiceProvider.GetRequiredService<IntegrationSecretProtection>()
        );
    }

    private void LogResolutionFailure(Exception ex)
    {
        logger.LogWarning(
            "Falha ao resolver integração XD do estabelecimento {ClinicId}: {ErrorType}",
            context.ClinicId,
            ex.GetType().Name
        );
    }
}
