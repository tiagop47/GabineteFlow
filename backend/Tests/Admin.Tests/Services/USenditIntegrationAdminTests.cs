using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Admin.Tests.Fakes;
using Microsoft.AspNetCore.DataProtection;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class USenditIntegrationAdminTests
{
    private static readonly IntegrationSecretProtection Protection = new(
        new EphemeralDataProtectionProvider()
    );

    private static AdminApplicationService Service(InMemoryAdminRepository repository) =>
        new(
            repository,
            TimeProvider.System,
            new SubscriptionAdminService(repository, TimeProvider.System),
            new IntegrationAdminService(repository, TimeProvider.System, secretProtection: Protection)
        );

    [Fact]
    public async Task Can_create_and_update_usendit_gateway_configuration()
    {
        var now = DateTimeOffset.UtcNow;
        var repository = new InMemoryAdminRepository();
        var org = new Organization(Guid.NewGuid(), "Clinica Central", null, null, now);
        repository.Organizations.Add(org);

        var service = Service(repository);

        // 1. Create
        var createReq = new ConfigureUSenditIntegrationRequest(
            "uSendit Gateway",
            "central_user",
            "super_secret_pw",
            "GabineteFlow",
            "Sandbox",
            1.0m,
            4.0m,
            250,
            1500,
            null
        );

        var created = await service.ConfigureUSenditIntegrationAsync(
            "admin_user",
            org.Id,
            null,
            createReq,
            default
        );

        Assert.NotNull(created);
        Assert.Equal(IntegrationProvider.USendit, created.Provider);
        Assert.Equal("uSendit Gateway", created.Name);
        Assert.Equal(org.Id, created.OrganizationId);

        var entity = repository.IntegrationConnections.Single(x => x.Id == created.Id);
        Assert.StartsWith(IntegrationSecretProtection.Prefix, entity.EncryptedConfiguration);
        Assert.DoesNotContain("super_secret_pw", entity.EncryptedConfiguration);
        Assert.DoesNotContain("central_user", entity.EncryptedConfiguration);
        var config = IntegrationConfigSerializer.DeserializeUSendit(
            entity.EncryptedConfiguration,
            org.Id,
            Protection
        );
        Assert.NotNull(config);
        Assert.Equal("central_user", config.Username);
        Assert.Equal("super_secret_pw", config.Password);
        Assert.Equal("GabineteFlow", config.SenderName);
        Assert.Equal("Sandbox", config.Mode);
        Assert.Equal(1.0m, config.PricePerSegmentPortugal);
        Assert.Equal(4.0m, config.PricePerSegmentInternational);
        Assert.Equal(250, config.DailyLimitOrg);
        Assert.Equal(1500, config.DailyLimitPlatform);

        // 2. Update without changing password (empty password should keep existing password)
        var updateReq = new ConfigureUSenditIntegrationRequest(
            "uSendit Gateway Renomeado",
            "central_user_renamed",
            "",
            "NovaClinica",
            "Live",
            1.2m,
            4.5m,
            500,
            2000,
            "https://custom.usendit.api"
        );

        var updated = await service.ConfigureUSenditIntegrationAsync(
            "admin_user",
            org.Id,
            created.Id,
            updateReq,
            default
        );

        Assert.Equal("uSendit Gateway Renomeado", updated.Name);
        var updatedEntity = repository.IntegrationConnections.Single(x => x.Id == created.Id);
        var updatedConfig = IntegrationConfigSerializer.DeserializeUSendit(
            updatedEntity.EncryptedConfiguration,
            org.Id,
            Protection
        );
        Assert.NotNull(updatedConfig);
        Assert.Equal("central_user_renamed", updatedConfig.Username);
        Assert.Equal("super_secret_pw", updatedConfig.Password); // preserved!
        Assert.Equal("NovaClinica", updatedConfig.SenderName);
        Assert.Equal("Live", updatedConfig.Mode);
        Assert.Equal(1.2m, updatedConfig.PricePerSegmentPortugal);
        Assert.Equal(4.5m, updatedConfig.PricePerSegmentInternational);
        Assert.Equal(500, updatedConfig.DailyLimitOrg);
        Assert.Equal(2000, updatedConfig.DailyLimitPlatform);
        Assert.Equal("https://custom.usendit.api", updatedConfig.Endpoint);
        Assert.All(
            repository.CommercialAuditEntries,
            entry => Assert.DoesNotContain("super_secret_pw", entry.Details ?? "")
        );
    }

    [Fact]
    public async Task Cannot_update_usendit_gateway_belonging_to_another_organization()
    {
        var now = DateTimeOffset.UtcNow;
        var repository = new InMemoryAdminRepository();
        var orgA = new Organization(Guid.NewGuid(), "Org A", null, null, now);
        var orgB = new Organization(Guid.NewGuid(), "Org B", null, null, now);
        var connection = new IntegrationConnection(
            Guid.NewGuid(),
            orgB.Id,
            "Gateway B",
            IntegrationProvider.USendit,
            IntegrationConfigSerializer.SerializeUSendit(
                new USenditConnectionConfig("b_user", "pw", "B", "Sandbox", 1, 4, 100, 1000, null)
            ),
            now
        );
        repository.Organizations.AddRange([orgA, orgB]);
        repository.IntegrationConnections.Add(connection);

        var service = Service(repository);

        var req = new ConfigureUSenditIntegrationRequest(
            "Hack",
            "user",
            "pw",
            "Hacker",
            "Live",
            1,
            1,
            1,
            1,
            null
        );

        await Assert.ThrowsAsync<AdminConflictException>(() =>
            service.ConfigureUSenditIntegrationAsync("actor", orgA.Id, connection.Id, req, default)
        );
    }

    [Fact]
    public async Task Test_usendit_fails_fast_when_credentials_empty()
    {
        var repository = new InMemoryAdminRepository();
        var service = Service(repository);

        var result = await service.TestUSenditIntegrationAsync(
            new ConfigureUSenditIntegrationRequest("", "", "", "", "Sandbox", 1, 4, 100, 1000, null),
            default
        );

        Assert.False(result.Success);
        Assert.Contains("obrigatórios", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task USendit_validates_fields_applies_defaults_and_rejects_duplicate_or_wrong_provider()
    {
        var now = DateTimeOffset.UtcNow;
        var repository = new InMemoryAdminRepository();
        var org = new Organization(Guid.NewGuid(), "Clinica Validacao", null, null, now);
        repository.Organizations.Add(org);
        var service = Service(repository);

        await Assert.ThrowsAsync<AdminConflictException>(() =>
            service.ConfigureUSenditIntegrationAsync(
                "admin",
                org.Id,
                null,
                new ConfigureUSenditIntegrationRequest(
                    "U",
                    "user",
                    "pw",
                    "Remetente",
                    "InvalidMode",
                    1,
                    4,
                    100,
                    1000,
                    null
                ),
                default
            )
        );
        await Assert.ThrowsAsync<AdminConflictException>(() =>
            service.ConfigureUSenditIntegrationAsync(
                "admin",
                org.Id,
                null,
                new ConfigureUSenditIntegrationRequest(
                    "U",
                    "user",
                    "pw",
                    "RemetenteComMaisDe16Chars",
                    "Sandbox",
                    1,
                    4,
                    100,
                    1000,
                    null
                ),
                default
            )
        );

        var created = await service.ConfigureUSenditIntegrationAsync(
            "admin",
            org.Id,
            null,
            new ConfigureUSenditIntegrationRequest("U", "user", "pw", "Clinica", "Sandbox", 0, 0, 0, 0, null),
            default
        );
        var stored = repository.IntegrationConnections.Single(x => x.Id == created.Id);
        var config = IntegrationConfigSerializer.DeserializeUSendit(
            stored.EncryptedConfiguration,
            org.Id,
            Protection
        );
        Assert.NotNull(config);
        Assert.Equal(1, config.PricePerSegmentPortugal);
        Assert.Equal(4, config.PricePerSegmentInternational);
        Assert.Equal(200, config.DailyLimitOrg);
        Assert.Equal(1000, config.DailyLimitPlatform);

        var duplicate = await Assert.ThrowsAsync<AdminConflictException>(() =>
            service.ConfigureUSenditIntegrationAsync(
                "admin",
                org.Id,
                null,
                new ConfigureUSenditIntegrationRequest(
                    "U2",
                    "user2",
                    "pw2",
                    "Clinica",
                    "Sandbox",
                    1,
                    4,
                    100,
                    1000,
                    null
                ),
                default
            )
        );
        Assert.Contains("já tem uma conta uSendit", duplicate.Message);

        var xdConnection = new IntegrationConnection(
            Guid.NewGuid(),
            org.Id,
            "XD",
            IntegrationProvider.Xd,
            "enc",
            now
        );
        repository.IntegrationConnections.Add(xdConnection);
        var wrongProvider = await Assert.ThrowsAsync<AdminConflictException>(() =>
            service.ConfigureUSenditIntegrationAsync(
                "admin",
                org.Id,
                xdConnection.Id,
                new ConfigureUSenditIntegrationRequest(
                    "U",
                    "user",
                    "pw",
                    "Clinica",
                    "Sandbox",
                    1,
                    4,
                    100,
                    1000,
                    null
                ),
                default
            )
        );
        Assert.Contains("uSendit", wrongProvider.Message);
    }
}
