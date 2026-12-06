using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Communications;
using GabineteFlow.Infrastructure.Integrations;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class StoredSmsAdminConfigurationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private AdminDbContext Database() =>
        new(new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options);

    [PostgresFact]
    public async Task Admin_configuration_round_trip_loads_canonical_endpoints_and_integer_credit_boundaries()
    {
        var protection = new IntegrationSecretProtection(new EphemeralDataProtectionProvider());
        var organizationId = Guid.NewGuid();
        await using (var setup = Database())
        {
            setup.Organizations.Add(
                new Organization(organizationId, "Synthetic round trip", null, null, DateTimeOffset.UtcNow)
            );
            await setup.SaveChangesAsync();
        }
        Guid? integrationId = null;
        foreach (var mode in new[] { "Sandbox", "Live" })
        {
            var host = mode == "Live" ? "api.usendit.pt" : "apitest.usendit.pt";
            var endpoint = $"https://{host}/v2/remoteusendit.asmx";
            await using (var database = Database())
            {
                var service = new IntegrationAdminService(
                    new AdminRepository(database),
                    TimeProvider.System,
                    secretProtection: protection
                );
                var configured = await service.ConfigureUSenditIntegrationAsync(
                    "synthetic-actor",
                    organizationId,
                    integrationId,
                    new ConfigureUSenditIntegrationRequest(
                        "SMS",
                        "test-user",
                        "test-password",
                        "TEST",
                        mode,
                        1,
                        int.MaxValue,
                        1,
                        int.MaxValue
                    ),
                    default
                );
                integrationId = configured.Id;
            }
            await using var reloaded = Database();
            var account = await new StoredSmsAccountSource(reloaded, protection).LoadAsync(
                organizationId,
                default
            );
            Assert.NotNull(account);
            Assert.Equal(
                $"{integrationId:N}:{(mode == "Sandbox" ? 1 : 2)}",
                account[ISmsAccountSource.AccountRevisionKey]
            );
            Assert.Equal(endpoint, account["USendit:Endpoint"]);
            Assert.Equal(mode, account["Communications:Delivery:Mode"]);
            Assert.Equal("1", account["USendit:CreditsPerSegmentPortugal"]);
            Assert.Equal("2147483647", account["USendit:CreditsPerSegmentInternational"]);
            Assert.Equal("1", account["Communications:Limits:SmsCreditsPerOrganizationPerDay"]);
            Assert.Equal("2147483647", account["Communications:Limits:SmsCreditsPlatformPerDay"]);
        }
    }
}
