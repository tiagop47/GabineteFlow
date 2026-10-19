using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GabineteFlow.Application.Tests.Integracao;

public sealed class XdAdapterTests
{
    [Fact]
    public async Task Unconfigured_adapter_exposes_no_capabilities_and_does_not_fake_empty_results()
    {
        var adapter = new XdReadAdapter(Options.Create(new XdOptions()), NullLogger<XdReadAdapter>.Instance);
        Assert.False(adapter.Capabilities.CustomerRead);
        Assert.False(adapter.Capabilities.Documents);
        await Assert.ThrowsAsync<XdNotConfiguredException>(() => adapter.GetCustomerAsync(1, default));
        await Assert.ThrowsAsync<XdNotConfiguredException>(() =>
            adapter.GetDailyTotalsAsync(new(2026, 10, 17), default)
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
            adapter.GetDailyTotalsAsync(new(2026, 10, 17), default)
        );
        Assert.False(adapter.Capabilities.CustomerWrite);
        await Assert.ThrowsAsync<XdUnavailableException>(() => adapter.GetEmployeesAsync(default));
        await Assert.ThrowsAsync<XdUnavailableException>(() =>
            adapter.GetDailyTotalsByEmployeeAsync(new(2026, 10, 17), default)
        );
    }

    [Fact]
    public async Task Unconfigured_adapter_rejects_employee_operations()
    {
        var adapter = new XdReadAdapter(Options.Create(new XdOptions()), NullLogger<XdReadAdapter>.Instance);
        await Assert.ThrowsAsync<XdNotConfiguredException>(() => adapter.GetEmployeesAsync(default));
        await Assert.ThrowsAsync<XdNotConfiguredException>(() =>
            adapter.GetDailyTotalsByEmployeeAsync(new(2026, 10, 17), default)
        );
    }

    [Fact]
    public async Task Real_xd_connection_reads_employees_and_daily_totals_when_available()
    {
        var options = new XdOptions
        {
            Host = "127.0.0.1",
            Port = 3308,
            Database = "xd",
            User = "root",
            Password = "xd",
        };
        var adapter = new XdReadAdapter(Options.Create(options), NullLogger<XdReadAdapter>.Instance);

        try
        {
            var employees = await adapter.GetEmployeesAsync(default);
            Assert.NotEmpty(employees);
            Assert.Contains(employees, e => !string.IsNullOrWhiteSpace(e.Name));

            var totals = await adapter.GetDailyTotalsByEmployeeAsync(
                DateOnly.FromDateTime(DateTime.Today),
                default
            );
            Assert.NotNull(totals);
        }
        catch (XdUnavailableException)
        {
            // Expected when MariaDB is not accessible in this environment
        }
    }
}
