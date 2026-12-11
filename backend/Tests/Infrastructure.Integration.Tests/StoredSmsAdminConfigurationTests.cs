using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Integrations;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Infrastructure.Integration.Tests;

public sealed class StoredSmsAdminConfigurationTests : IAsyncLifetime
{
    // One database per test: the Admin refuses an installation with more than one company, and each test seeds one.
    private readonly PostgresFixture fixture = new();

    public Task InitializeAsync() => fixture.InitializeAsync();

    public Task DisposeAsync() => fixture.DisposeAsync();

    private AdminDbContext Database() =>
        new(new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options);

    private static readonly ConfigureUSenditIntegrationRequest Request = new(
        "SMS",
        "account-a",
        "test-password",
        "TEST",
        "Sandbox",
        1,
        4,
        10,
        100
    );

    [PostgresTheory]
    [InlineData(true, "username")]
    [InlineData(false, "mode")]
    [InlineData(false, "archive")]
    public async Task Unresolved_sms_prevents_account_replacement_but_allows_password_rotation(
        bool processing,
        string change
    )
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var admin = Database();
        var organizationId = await SeedOrganizationAsync(admin, "SMS de teste");
        var clinic = new Clinic(Guid.NewGuid(), "SMS de teste");
        db.Clinics.Add(clinic);
        db.ClinicOrganizations.Add(new ClinicOrganization(clinic.Id, organizationId));
        await db.SaveChangesAsync();

        var protection = new IntegrationSecretProtection(new EphemeralDataProtectionProvider());
        var service = new IntegrationAdminService(
            new AdminRepository(admin),
            TimeProvider.System,
            secretProtection: protection
        );
        Task<IntegrationConnectionView> ConfigureAsync(
            Guid? integrationId,
            ConfigureUSenditIntegrationRequest request
        ) =>
            service.ConfigureUSenditIntegrationAsync("test", organizationId, integrationId, request, default);

        var original = await ConfigureAsync(null, Request);
        var message = OutboxMessage.Create(
            clinic.Id,
            organizationId,
            "sms",
            "+351900000000",
            null,
            null,
            "Fixture only",
            original.Id.ToString()
        );
        if (processing)
            message.MarkProcessing();
        else
            message.MarkUnknown("Fixture timeout");
        db.Set<OutboxMessage>().Add(message);
        await db.SaveChangesAsync();

        var failure = await Assert.ThrowsAsync<AdminConflictException>(() =>
            change switch
            {
                "username" => ConfigureAsync(original.Id, Request with { Username = "account-b" }),
                "mode" => ConfigureAsync(original.Id, Request with { Mode = "Live" }),
                _ => service.DeleteIntegrationAsync("test", original.Id, default),
            }
        );
        Assert.Contains("reconcilie os envios na conta original", failure.Message);
        await ConfigureAsync(original.Id, Request with { Password = "rotated-test-password" });

        await using var stored = Database();
        var account = await new StoredSmsAccountSource(stored, protection).LoadAsync(organizationId, default);
        Assert.NotNull(account);
        Assert.Equal("account-a", account["USendit:Username"]);
        Assert.Equal("Sandbox", account["Communications:Delivery:Mode"]);
        Assert.Equal("rotated-test-password", account["USendit:Password"]);
    }

    [PostgresFact]
    public async Task Admin_configuration_round_trip_loads_canonical_endpoints_and_integer_credit_boundaries()
    {
        var protection = new IntegrationSecretProtection(new EphemeralDataProtectionProvider());
        await using var setup = Database();
        var organizationId = await SeedOrganizationAsync(setup, "Synthetic round trip");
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
                        1000,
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
            Assert.Equal("1000", account["USendit:CreditsPerSegmentInternational"]);
            Assert.Equal("1", account["Communications:Limits:SmsCreditsPerOrganizationPerDay"]);
            Assert.Equal("2147483647", account["Communications:Limits:SmsCreditsPlatformPerDay"]);
        }
    }

    private static async Task<Guid> SeedOrganizationAsync(AdminDbContext db, string name)
    {
        var organizationId = Guid.NewGuid();
        db.Organizations.Add(new Organization(organizationId, name, null, null, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
        return organizationId;
    }
}
