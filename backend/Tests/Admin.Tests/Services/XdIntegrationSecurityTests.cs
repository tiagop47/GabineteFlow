using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Admin.Tests.Fakes;
using Microsoft.AspNetCore.DataProtection;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class XdIntegrationSecurityTests
{
    [Fact]
    public void Xd_ciphertext_requires_the_correct_provider_company_and_key()
    {
        var protection = new IntegrationSecretProtection(new EphemeralDataProtectionProvider());
        var organization = Guid.NewGuid();
        var raw = IntegrationConfigSerializer.Serialize(
            new XdConnectionConfig("xd.internal", 3308, "xd", "reader", "private-secret", 1)
        );
        var encrypted = protection.Protect(organization, raw, IntegrationProvider.Xd);

        Assert.StartsWith(IntegrationSecretProtection.XdPrefix, encrypted);
        Assert.DoesNotContain("private-secret", encrypted);
        Assert.DoesNotContain("reader", encrypted);
        Assert.Equal(raw, protection.Read(organization, encrypted, IntegrationProvider.Xd));
        Assert.Null(protection.Read(organization, encrypted));
        Assert.Null(protection.Read(Guid.NewGuid(), encrypted, IntegrationProvider.Xd));
        Assert.Null(
            new IntegrationSecretProtection(new EphemeralDataProtectionProvider()).Read(
                organization,
                encrypted,
                IntegrationProvider.Xd
            )
        );
        Assert.Null(IntegrationConfigSerializer.DeserializeXd(encrypted, organization, null));
        Assert.Null(
            IntegrationConfigSerializer.DeserializeXd(
                IntegrationSecretProtection.XdPrefix + "corrupted",
                organization,
                protection
            )
        );
        Assert.Null(IntegrationConfigSerializer.DeserializeUSendit(encrypted, organization, protection));
        Assert.Null(
            IntegrationConfigSerializer.DeserializeXd(
                protection.Protect(organization, raw),
                organization,
                protection
            )
        );
    }

    [Fact]
    public async Task Saving_encrypts_xd_and_blank_password_preserves_the_existing_secret()
    {
        var repository = new InMemoryAdminRepository();
        var company = new Organization(Guid.NewGuid(), "Test company", null, null, DateTimeOffset.UtcNow);
        repository.Organizations.Add(company);
        var protection = new IntegrationSecretProtection(new EphemeralDataProtectionProvider());
        var service = new IntegrationAdminService(
            repository,
            repository,
            repository,
            repository,
            repository,
            TimeProvider.System,
            secretProtection: protection
        );
        var request = new ConfigureXdIntegrationRequest(
            "XD",
            "xd.internal",
            3308,
            "xd",
            "reader",
            "private-secret",
            1
        );

        var view = await service.ConfigureXdIntegrationAsync("actor", company.Id, null, request, [], default);
        var stored = Assert.Single(repository.IntegrationConnections);
        Assert.StartsWith(IntegrationSecretProtection.XdPrefix, stored.EncryptedConfiguration);
        Assert.DoesNotContain("private-secret", stored.EncryptedConfiguration);
        await service.ConfigureXdIntegrationAsync(
            "actor",
            company.Id,
            view.Id,
            request with
            {
                Password = "",
                Host = "new.internal",
            },
            [],
            default
        );
        stored = Assert.Single(repository.IntegrationConnections);
        var config = IntegrationConfigSerializer.DeserializeXd(
            stored.EncryptedConfiguration,
            company.Id,
            protection
        )!;
        Assert.Equal("private-secret", config.Password);
        Assert.Equal("new.internal", config.Host);

        var wrongKey = new IntegrationAdminService(
            repository,
            repository,
            repository,
            repository,
            repository,
            TimeProvider.System,
            secretProtection: new IntegrationSecretProtection(new EphemeralDataProtectionProvider())
        );
        var before = stored.EncryptedConfiguration;
        await Assert.ThrowsAsync<AdminConflictException>(() =>
            wrongKey.ConfigureXdIntegrationAsync(
                "actor",
                company.Id,
                view.Id,
                request with
                {
                    Password = "",
                },
                [],
                default
            )
        );
        Assert.Equal(before, Assert.Single(repository.IntegrationConnections).EncryptedConfiguration);
    }
}
