using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Infrastructure.Integrations;

// Never reuse the process-wide XD credentials across tenants, including implicit customer sync.
public sealed class UnavailableXdService : IXdIntegrationService
{
    public Guid ConnectionId => Guid.Empty;
    public XdCapabilities Capabilities => new(false, false);

    public Task<XdArticleCatalog> GetArticleCatalogAsync(CancellationToken ct)
    {
        throw new XdNotConfiguredException();
    }

    public Task<XdContactWriteResult> WriteCustomerContactAsync(
        int customerId,
        string customerKey,
        XdContactField field,
        string? expected,
        string value,
        CancellationToken ct
    )
    {
        throw new XdNotConfiguredException();
    }

    public Task<IReadOnlyList<XdCustomer>> SearchCustomersAsync(
        string query,
        int afterId,
        CancellationToken ct
    )
    {
        throw new XdNotConfiguredException();
    }

    public Task<IReadOnlyList<XdCustomer>> GetAllCustomersAsync(CancellationToken ct)
    {
        throw new XdNotConfiguredException();
    }

    public Task<XdCustomer?> GetCustomerAsync(int id, CancellationToken ct)
    {
        throw new XdNotConfiguredException();
    }

    public Task<IReadOnlyList<XdCustomerBirthday>> GetCustomerBirthdaysAsync(
        IReadOnlyCollection<string> customerKeys,
        CancellationToken ct
    )
    {
        throw new XdNotConfiguredException();
    }

    public Task<IReadOnlyList<XdMethodTotal>> GetDailyTotalsAsync(DateOnly date, CancellationToken ct)
    {
        throw new XdNotConfiguredException();
    }

    public Task<IReadOnlyList<XdEmployee>> GetEmployeesAsync(CancellationToken ct)
    {
        throw new XdNotConfiguredException();
    }

    public Task<IReadOnlyList<XdEmployeeDailyTotal>> GetDailyTotalsByEmployeeAsync(
        DateOnly date,
        CancellationToken ct
    )
    {
        throw new XdNotConfiguredException();
    }

    public Task<IReadOnlyList<XdBilledDay>> GetBilledDaysAsync(
        IReadOnlyCollection<string> customerKeys,
        DateOnly from,
        DateOnly to,
        CancellationToken ct
    )
    {
        throw new XdNotConfiguredException();
    }
}
