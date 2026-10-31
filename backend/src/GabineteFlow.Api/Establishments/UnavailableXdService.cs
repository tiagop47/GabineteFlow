using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Api.Establishments;

// Never reuse the process-wide XD credentials across tenants, including implicit customer sync.
public sealed class UnavailableXdService : IXdIntegrationService
{
    public Guid ConnectionId => Guid.Empty;
    public XdCapabilities Capabilities => new(false, false);

    public Task<IReadOnlyList<XdCustomer>> SearchCustomersAsync(
        string query,
        int afterId,
        CancellationToken ct
    ) => throw new XdNotConfiguredException();

    public Task<IReadOnlyList<XdCustomer>> GetAllCustomersAsync(CancellationToken ct) =>
        throw new XdNotConfiguredException();

    public Task<XdCustomer?> GetCustomerAsync(int id, CancellationToken ct) =>
        throw new XdNotConfiguredException();

    public Task<XdCustomer> CreateCustomerAsync(
        string name,
        string? email,
        string? phone,
        string? taxNumber,
        CancellationToken ct
    ) => throw new XdNotConfiguredException();

    public Task<IReadOnlyList<XdMethodTotal>> GetDailyTotalsAsync(DateOnly date, CancellationToken ct) =>
        throw new XdNotConfiguredException();

    public Task<IReadOnlyList<XdEmployee>> GetEmployeesAsync(CancellationToken ct) =>
        throw new XdNotConfiguredException();

    public Task<IReadOnlyList<XdEmployeeDailyTotal>> GetDailyTotalsByEmployeeAsync(
        DateOnly date,
        CancellationToken ct
    ) => throw new XdNotConfiguredException();

    public Task<IReadOnlyList<XdBilledDay>> GetBilledDaysAsync(
        IReadOnlyCollection<string> customerKeys,
        DateOnly from,
        DateOnly to,
        CancellationToken ct
    ) => throw new XdNotConfiguredException();
}
