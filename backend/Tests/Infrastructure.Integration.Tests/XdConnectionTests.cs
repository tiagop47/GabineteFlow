using GabineteFlow.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class XdConnectionFactAttribute : FactAttribute
{
    public XdConnectionFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GABINETEFLOW_TEST_XD_CONNECTION")))
        {
            Skip = "Configure GABINETEFLOW_TEST_XD_CONNECTION para uma base XD de testes só de leitura.";
        }
    }
}

public sealed class XdConnectionTests
{
    [XdConnectionFact]
    public async Task Real_xd_connection_reads_employees_and_daily_totals_when_available()
    {
        var adapter = new XdReadAdapter(
            Options.Create(
                new XdOptions
                {
                    ConnectionId = Guid.NewGuid().ToString(),
                    ConnectionString =
                        Environment.GetEnvironmentVariable("GABINETEFLOW_TEST_XD_CONNECTION")
                        ?? throw new InvalidOperationException("Configure GABINETEFLOW_TEST_XD_CONNECTION."),
                }
            ),
            NullLogger<XdReadAdapter>.Instance
        );
        var employees = await adapter.GetEmployeesAsync(default);
        Assert.NotEmpty(employees);
        Assert.Contains(employees, e => !string.IsNullOrWhiteSpace(e.Name));
        var totals = await adapter.GetDailyTotalsByEmployeeAsync(
            DateOnly.FromDateTime(DateTime.Today),
            default
        );
        Assert.NotNull(totals);
        var catalog = await adapter.GetArticleCatalogAsync(default);
        Assert.Equal(adapter.ConnectionId, catalog.ConnectionId);
        Assert.NotEmpty(catalog.Families);
        Assert.NotEmpty(catalog.SeenArticleKeys);
    }
}
