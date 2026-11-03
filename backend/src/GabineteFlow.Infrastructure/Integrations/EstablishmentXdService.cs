using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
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
        if (resolvedService is not null)
            return resolvedService;

        if (context.ClinicId != Guid.Empty)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var adminDb = scope.ServiceProvider.GetService<AdminDbContext>();
                if (adminDb is not null)
                {
                    var integration = (
                        from map in adminDb.EstablishmentIntegrations
                        join conn in adminDb.IntegrationConnections
                            on map.IntegrationConnectionId equals conn.Id
                        join establishment in adminDb.Establishments
                            on map.EstablishmentId equals establishment.Id
                        where
                            map.EstablishmentId == context.ClinicId
                            && conn.Provider == IntegrationProvider.Xd
                            && conn.OrganizationId == establishment.OrganizationId
                            && establishment.Active
                        select conn
                    ).FirstOrDefault();

                    if (integration is not null)
                    {
                        var config = IntegrationConfigSerializer.DeserializeXd(
                            integration.EncryptedConfiguration,
                            integration.OrganizationId,
                            scope.ServiceProvider.GetRequiredService<IntegrationSecretProtection>()
                        );
                        if (
                            config is not null
                            && !string.IsNullOrWhiteSpace(config.Host)
                            && !string.IsNullOrWhiteSpace(config.User)
                        )
                        {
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
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    "Falha ao resolver integração XD do estabelecimento {ClinicId}: {ErrorType}",
                    context.ClinicId,
                    ex.GetType().Name
                );
            }
        }

        return resolvedService = new UnavailableXdService();
    }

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
    ) => GetService().GetCustomerBirthdaysAsync(customerKeys, ct);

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
