using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Api.Establishments;
using GabineteFlow.Infrastructure.Integrations;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class StoredSmsAccountSourceTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private AdminDbContext Database()
    {
        return new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
    }

    [PostgresFact]
    public async Task Loads_only_the_requested_organization_and_ignores_archived_and_other_providers()
    {
        await using var database = Database();
        var now = DateTimeOffset.UtcNow;
        var organization = new Organization(Guid.NewGuid(), "SMS account source", null, null, now);
        var other = new Organization(Guid.NewGuid(), "Other SMS account", null, null, now);
        database.Organizations.AddRange(organization, other);
        database.IntegrationConnections.AddRange(
            Connection(organization.Id, Account("selected"), now),
            Connection(other.Id, Account("foreign"), now.AddMinutes(5)),
            new IntegrationConnection(
                Guid.NewGuid(),
                organization.Id,
                "XD",
                IntegrationProvider.Xd,
                "{}",
                now.AddMinutes(10)
            )
        );
        var archived = Connection(organization.Id, Account("archived"), now.AddMinutes(15));
        archived.Archive();
        database.IntegrationConnections.Add(archived);
        await database.SaveChangesAsync();

        var source = new StoredSmsAccountSource(database);
        var loaded = await source.LoadAsync(organization.Id, default);

        Assert.NotNull(loaded);
        Assert.Equal("selected", loaded["USendit:Username"]);
        Assert.Equal("test-password", loaded["USendit:Password"]);
        Assert.Equal("TEST", loaded["USendit:Sender"]);
        Assert.Equal("https://apitest.usendit.pt/v2/remoteusendit.asmx", loaded["USendit:Endpoint"]);
        Assert.Equal("1", loaded["USendit:CreditsPerSegmentPortugal"]);
        Assert.Equal("4", loaded["USendit:CreditsPerSegmentInternational"]);
        Assert.Equal("12", loaded["Communications:Limits:SmsCreditsPerOrganizationPerDay"]);
        Assert.Equal("50", loaded["Communications:Limits:SmsCreditsPlatformPerDay"]);
        Assert.Null(await source.LoadAsync(Guid.NewGuid(), default));
        Assert.Null(await source.LoadAsync(Guid.Empty, default));
    }

    [PostgresFact]
    public async Task Invalid_latest_configuration_never_falls_back_to_an_older_account()
    {
        await using var database = Database();
        var now = DateTimeOffset.UtcNow;
        var organization = new Organization(Guid.NewGuid(), "Invalid SMS account", null, null, now);
        database.Organizations.Add(organization);
        // Only one active account per company can exist, so an older valid account is archived.
        var older = Connection(organization.Id, Account("older"), now);
        older.Archive();
        database.IntegrationConnections.AddRange(
            older,
            new IntegrationConnection(
                Guid.NewGuid(),
                organization.Id,
                "Invalid",
                IntegrationProvider.USendit,
                "{invalid",
                now.AddMinutes(1)
            )
        );
        await database.SaveChangesAsync();

        Assert.Null(await new StoredSmsAccountSource(database).LoadAsync(organization.Id, default));
    }

    [PostgresFact]
    public async Task Refuses_fractional_prices_untrusted_endpoints_and_invalid_modes()
    {
        await using var database = Database();
        var now = DateTimeOffset.UtcNow;
        var configurations = new[]
        {
            Account("fraction") with
            {
                PricePerSegmentPortugal = 1.5m,
            },
            Account("host") with
            {
                Endpoint = "https://example.com/v2/remoteusendit.asmx",
            },
            Account("wrong-environment") with
            {
                Endpoint = "https://api.usendit.pt/v2/remoteusendit.asmx",
            },
            Account("mode") with
            {
                Mode = "Unknown",
            },
            Account("limit") with
            {
                DailyLimitOrg = 0,
            },
            Account("password") with
            {
                Password = "",
            },
        };
        var organizations = configurations
            .Select((_, index) => new Organization(Guid.NewGuid(), $"Invalid SMS {index}", null, null, now))
            .ToArray();
        database.Organizations.AddRange(organizations);
        for (var index = 0; index < configurations.Length; index++)
        {
            database.IntegrationConnections.Add(
                Connection(organizations[index].Id, configurations[index], now)
            );
        }

        await database.SaveChangesAsync();

        var source = new StoredSmsAccountSource(database);
        foreach (var organization in organizations)
        {
            Assert.Null(await source.LoadAsync(organization.Id, default));
        }
    }

    [PostgresFact]
    public async Task Live_requires_explicit_mode_and_uses_production_endpoint_without_global_configuration()
    {
        await using var database = Database();
        var now = DateTimeOffset.UtcNow;
        var organization = new Organization(Guid.NewGuid(), "Live SMS account", null, null, now);
        database.Organizations.Add(organization);
        database.IntegrationConnections.Add(
            Connection(organization.Id, Account("live") with { Mode = "Live" }, now)
        );
        await database.SaveChangesAsync();

        var loaded = await new StoredSmsAccountSource(database).LoadAsync(organization.Id, default);

        Assert.NotNull(loaded);
        Assert.Equal("Live", loaded["Communications:Delivery:Mode"]);
        Assert.Equal("https://api.usendit.pt/v2/remoteusendit.asmx", loaded["USendit:Endpoint"]);
    }

    private static USenditConnectionConfig Account(string username)
    {
        return new USenditConnectionConfig(username, "test-password", "TEST", "Sandbox", 1m, 4m, 12, 50);
    }

    private static IntegrationConnection Connection(
        Guid organization,
        USenditConnectionConfig account,
        DateTimeOffset now
    )
    {
        return new IntegrationConnection(
            Guid.NewGuid(),
            organization,
            "SMS",
            IntegrationProvider.USendit,
            IntegrationConfigSerializer.SerializeUSendit(account),
            now
        );
    }
}
