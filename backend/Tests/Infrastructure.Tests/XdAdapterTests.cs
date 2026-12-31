using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GabineteFlow.Infrastructure.Tests;

public sealed class XdAdapterTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Successful_operations_log_only_when_information_is_enabled(bool enabled)
    {
        var logger = new RecordingLogger(enabled);
        var connection = Guid.NewGuid();

        XdReadAdapter.LogReadSucceeded(logger, "GetCustomer", 1, connection, 11);
        XdReadAdapter.LogArticleCatalogSucceeded(logger, 2, 3, 4, connection, 12);
        XdReadAdapter.LogContactWriteSucceeded(logger, XdContactField.Email, connection, 13);

        if (!enabled)
        {
            Assert.Empty(logger.Events);
            return;
        }

        Assert.Collection(
            logger.Events,
            read =>
            {
                Assert.Equal("GetCustomer", read["Operation"]);
                Assert.Equal(1, read["Count"]);
            },
            catalog =>
            {
                Assert.Equal(2, catalog["Families"]);
                Assert.Equal(3, catalog["Articles"]);
                Assert.Equal(4, catalog["Skipped"]);
            },
            write => Assert.Equal(XdContactField.Email, write["Field"])
        );
        Assert.All(logger.Events, fields => Assert.Equal(connection, fields["ConnectionId"]));
        Assert.Equal(new long[] { 11, 12, 13 }, logger.Events.Select(fields => (long)fields["DurationMs"]!));
    }

    [Fact]
    public void An_explicit_legacy_id_is_preserved_when_connection_settings_change()
    {
        var expected = new Guid("68673da5-48c5-16eb-c68f-93d625127857");
        var adapter = new XdReadAdapter(
            Options.Create(
                new XdOptions
                {
                    ConnectionId = expected.ToString(),
                    ConnectionString = "Server=localhost;Database=xd_relocated",
                }
            ),
            NullLogger<XdReadAdapter>.Instance
        );
        Assert.Equal(expected, adapter.ConnectionId);
        Assert.True(adapter.Capabilities.CustomerRead);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("invalid-identity", true)]
    [InlineData("00000000-0000-0000-0000-000000000000", false)]
    public void Configured_adapter_requires_a_nonempty_guid_without_logging_configuration(
        string? id,
        bool useHost
    )
    {
        var logger = new RecordingLogger(enabled: true);
        var options = new XdOptions
        {
            ConnectionId = id,
            ConnectionString = useHost ? "" : "Server=localhost;Database=private-test-value",
            Host = useHost ? "private-test-value" : null,
            User = useHost ? "synthetic-user" : null,
        };

        var error = Assert.Throws<InvalidOperationException>(() =>
            new XdReadAdapter(Options.Create(options), logger)
        );

        Assert.Equal("Configured XD adapters require a non-empty ConnectionId GUID.", error.Message);
        Assert.Empty(logger.Events);
    }

    private sealed class RecordingLogger(bool enabled) : ILogger<XdReadAdapter>
    {
        public List<Dictionary<string, object?>> Events { get; } = [];

        public bool IsEnabled(LogLevel logLevel) => enabled && logLevel == LogLevel.Information;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        )
        {
            Assert.Equal(LogLevel.Information, logLevel);
            Assert.Null(exception);
            var fields = Assert.IsType<IEnumerable<KeyValuePair<string, object?>>>(state, exactMatch: false);
            Events.Add(fields.ToDictionary());
        }
    }

    [Fact]
    public async Task Unconfigured_adapter_exposes_no_capabilities_and_does_not_fake_empty_results()
    {
        var adapter = new XdReadAdapter(Options.Create(new XdOptions()), NullLogger<XdReadAdapter>.Instance);
        Assert.Equal(Guid.Empty, adapter.ConnectionId);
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
