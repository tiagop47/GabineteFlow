using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GabineteFlow.Infrastructure.Tests;

public sealed class XdAdapterTests
{
    [Fact]
    public async Task Unconfigured_adapter_exposes_no_capabilities_and_does_not_fake_empty_results()
    {
        var adapter = new XdReadAdapter(Options.Create(new XdOptions()), NullLogger<XdReadAdapter>.Instance);
        Assert.False(adapter.Capabilities.CustomerRead);
        Assert.False(adapter.Capabilities.Documents);
        await Assert.ThrowsAsync<XdNotConfiguredException>(() => adapter.GetArticleCatalogAsync(default));
        await Assert.ThrowsAsync<XdNotConfiguredException>(() =>
            adapter.GetCustomerBirthdaysAsync(["customer"], default)
        );
        await Assert.ThrowsAsync<XdNotConfiguredException>(() => adapter.GetCustomerAsync(1, default));
        await Assert.ThrowsAsync<XdNotConfiguredException>(() =>
            adapter.GetDailyTotalsAsync(new DateOnly(2026, 10, 17), default)
        );
    }

    [Fact]
    public async Task Invalid_connection_is_an_explicit_dependency_failure()
    {
        var adapter = new XdReadAdapter(
            Options.Create(
                new XdOptions
                {
                    ConnectionId = Guid.NewGuid().ToString(),
                    CustomerEntityType = "7",
                    ConnectionString = "NotAValidConnectionOption=true",
                }
            ),
            NullLogger<XdReadAdapter>.Instance
        );
        await Assert.ThrowsAsync<XdUnavailableException>(() => adapter.GetCustomerAsync(1, default));
        await Assert.ThrowsAsync<XdUnavailableException>(() =>
            adapter.GetDailyTotalsAsync(new DateOnly(2026, 10, 17), default)
        );
        Assert.False(adapter.Capabilities.CustomerWrite);
        await Assert.ThrowsAsync<XdUnavailableException>(() => adapter.GetArticleCatalogAsync(default));
        await Assert.ThrowsAsync<XdUnavailableException>(() =>
            adapter.GetCustomerBirthdaysAsync(["customer"], default)
        );
        await Assert.ThrowsAsync<XdUnavailableException>(() => adapter.GetEmployeesAsync(default));
        await Assert.ThrowsAsync<XdUnavailableException>(() =>
            adapter.GetDailyTotalsByEmployeeAsync(new DateOnly(2026, 10, 17), default)
        );
    }

    [Fact]
    public async Task Unconfigured_adapter_rejects_employee_operations()
    {
        var adapter = new XdReadAdapter(Options.Create(new XdOptions()), NullLogger<XdReadAdapter>.Instance);
        await Assert.ThrowsAsync<XdNotConfiguredException>(() => adapter.GetEmployeesAsync(default));
        await Assert.ThrowsAsync<XdNotConfiguredException>(() =>
            adapter.GetDailyTotalsByEmployeeAsync(new DateOnly(2026, 10, 17), default)
        );
    }
}
