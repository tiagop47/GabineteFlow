using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Commercial;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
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

    private IXdIntegrationService ResolveService()
    {
        if (resolvedService is not null)
            return resolvedService;

        if (context.ClinicId == Guid.Empty)
            return resolvedService = new UnavailableXdService();

        using var scope = scopeFactory.CreateScope();
        var adminDb = scope.ServiceProvider.GetService<AdminDbContext>();
        var integration = adminDb is null
            ? null
            : (
                from map in adminDb.EstablishmentIntegrations
                join conn in adminDb.IntegrationConnections on map.IntegrationConnectionId equals conn.Id
                join establishment in adminDb.Establishments on map.EstablishmentId equals establishment.Id
                where
                    map.EstablishmentId == context.ClinicId
                    && conn.Provider == IntegrationProvider.Xd
                    && conn.Status != "Archived"
                    && conn.OrganizationId == establishment.OrganizationId
                    && establishment.Active
                select conn
            ).FirstOrDefault();

        if (integration is null)
            return resolvedService = new UnavailableXdService();

        var modules = scope.ServiceProvider.GetService<IOrganizationModules>();
        if (
            modules is null
            || !modules
                .HasModuleAsync(integration.OrganizationId, ModuleCatalog.XdSync, CancellationToken.None)
                .GetAwaiter()
                .GetResult()
        )
            return resolvedService = new UnavailableXdService();

        var config =
            IntegrationConfigSerializer.DeserializeXd(
                integration.EncryptedConfiguration,
                integration.OrganizationId,
                scope.ServiceProvider.GetRequiredService<IntegrationSecretProtection>()
            ) ?? throw new InvalidOperationException("Stored XD configuration is unreadable.");
        if (string.IsNullOrWhiteSpace(config.Host) || string.IsNullOrWhiteSpace(config.User))
            return resolvedService = new UnavailableXdService();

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

    private void LogResolutionFailure(Exception ex) =>
        logger.LogWarning(
            "Falha ao resolver integração XD do estabelecimento {ClinicId}: {ErrorType}",
            context.ClinicId,
            ex.GetType().Name
        );

    public Guid ConnectionId => GetService().ConnectionId;

    public XdCapabilities Capabilities => GetService().Capabilities;

    public Task<XdArticleCatalog> GetArticleCatalogAsync(CancellationToken ct) =>
        GetService().GetArticleCatalogAsync(ct);

    public Task<XdContactWriteResult> WriteCustomerContactAsync(
        int customerId,
        string customerKey,
        XdContactField field,
        string? expected,
        string value,
        CancellationToken ct
    ) => GetService().WriteCustomerContactAsync(customerId, customerKey, field, expected, value, ct);

    public Task<IReadOnlyList<XdCustomer>> SearchCustomersAsync(
        string query,
        int afterId,
        CancellationToken ct
    ) => GetService().SearchCustomersAsync(query, afterId, ct);

    public Task<IReadOnlyList<XdCustomer>> GetAllCustomersAsync(CancellationToken ct) =>
        GetService().GetAllCustomersAsync(ct);

    public Task<XdCustomer?> GetCustomerAsync(int id, CancellationToken ct) =>
        GetService().GetCustomerAsync(id, ct);

    public Task<IReadOnlyList<XdCustomerBirthday>> GetCustomerBirthdaysAsync(
        IReadOnlyCollection<string> customerKeys,
        CancellationToken ct
    )
    {
        ct.ThrowIfCancellationRequested();
        IXdIntegrationService xd;
        try
        {
            xd = ResolveService();
        }
        catch (Exception ex)
        {
            ct.ThrowIfCancellationRequested();
            // The birthday worker must retry an unavailable configuration lookup.
            LogResolutionFailure(ex);
            throw new XdUnavailableException();
        }
        return xd.GetCustomerBirthdaysAsync(customerKeys, ct);
    }

    public Task<IReadOnlyList<XdMethodTotal>> GetDailyTotalsAsync(DateOnly date, CancellationToken ct) =>
        GetService().GetDailyTotalsAsync(date, ct);

    public Task<IReadOnlyList<XdEmployee>> GetEmployeesAsync(CancellationToken ct) =>
        GetService().GetEmployeesAsync(ct);

    public Task<IReadOnlyList<XdEmployeeDailyTotal>> GetDailyTotalsByEmployeeAsync(
        DateOnly date,
        CancellationToken ct
    ) => GetService().GetDailyTotalsByEmployeeAsync(date, ct);

    public Task<IReadOnlyList<XdBilledDay>> GetBilledDaysAsync(
        IReadOnlyCollection<string> customerKeys,
        DateOnly from,
        DateOnly to,
        CancellationToken ct
    ) => GetService().GetBilledDaysAsync(customerKeys, from, to, ct);
}
