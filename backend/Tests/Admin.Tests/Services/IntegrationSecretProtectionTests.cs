using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Enums;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class IntegrationSecretProtectionTests
{
    [Fact]
    public void Ciphertext_is_bound_to_the_organization_and_cannot_be_read_with_another_key()
    {
        var protection = new IntegrationSecretProtection(new EphemeralDataProtectionProvider());
        var company = Guid.NewGuid();
        const string json = "{\"Username\":\"company-user\",\"Password\":\"private-password\"}";
        var encrypted = protection.Protect(company, json);

        Assert.StartsWith(IntegrationSecretProtection.Prefix, encrypted);
        Assert.DoesNotContain("company-user", encrypted);
        Assert.DoesNotContain("private-password", encrypted);
        Assert.Equal(json, protection.Read(company, encrypted));
        Assert.Null(protection.Read(Guid.NewGuid(), encrypted));
        Assert.Null(
            new IntegrationSecretProtection(new EphemeralDataProtectionProvider()).Read(company, encrypted)
        );
        Assert.Null(protection.Read(company, IntegrationSecretProtection.Prefix + "corrupted"));
        Assert.Null(IntegrationConfigSerializer.DeserializeUSendit(encrypted, Guid.NewGuid(), protection));
        Assert.Null(IntegrationConfigSerializer.DeserializeUSendit(encrypted, company, null));
    }

    [Fact]
    public void Legacy_json_is_readable_but_unknown_envelopes_never_fall_back_to_plaintext()
    {
        var protection = new IntegrationSecretProtection(new EphemeralDataProtectionProvider());
        const string legacy = "{\"Username\":\"legacy\",\"Password\":\"secret\"}";
        Assert.Equal(
            "legacy",
            IntegrationConfigSerializer.DeserializeUSendit(legacy, Guid.NewGuid(), protection)!.Username
        );
        Assert.Null(protection.Read(Guid.NewGuid(), "gf:usendit:v2:" + legacy));
        Assert.Null(protection.Read(Guid.NewGuid(), "invalid"));
    }

    [Theory]
    [InlineData(IntegrationProvider.USendit)]
    [InlineData(IntegrationProvider.Xd)]
    public void Independent_hosts_share_persisted_keys_without_sharing_session_configuration(
        IntegrationProvider integrationProvider
    )
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "gf-integration-secret-tests-" + Guid.NewGuid().ToString("N")
        );
        try
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(
                    new Dictionary<string, string?> { ["IntegrationSecrets:Path"] = directory }
                )
                .Build();
            var admin = IntegrationSecretRegistration.Create(
                configuration,
                new EnvironmentStub("/different/admin")
            );
            var organization = Guid.NewGuid();
            var encrypted = admin.Protect(
                organization,
                "{\"Password\":\"shared-secret\"}",
                integrationProvider
            );
            var restartedApi = IntegrationSecretRegistration.Create(
                configuration,
                new EnvironmentStub("/different/api")
            );
            Assert.Equal(
                "{\"Password\":\"shared-secret\"}",
                restartedApi.Read(organization, encrypted, integrationProvider)
            );
            Assert.NotEmpty(Directory.GetFiles(directory, "*.xml"));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    [Fact]
    public void Production_refuses_unprotected_key_storage()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?> { ["IntegrationSecrets:Path"] = Path.GetTempPath() }
            )
            .Build();
        Assert.Throws<InvalidOperationException>(() =>
            IntegrationSecretRegistration.Create(
                configuration,
                new EnvironmentStub(Path.GetTempPath()) { EnvironmentName = Environments.Production }
            )
        );
    }

    [Fact]
    public void Normal_maximum_provider_credentials_fit_the_existing_column_after_encryption()
    {
        var configuration = new USenditConnectionConfig(
            new string('u', 256),
            new string('p', 20),
            new string('s', 16),
            "Live",
            1,
            4,
            200,
            1000,
            "https://api.usendit.pt/v2/remoteusendit.asmx"
        );
        var protection = new IntegrationSecretProtection(new EphemeralDataProtectionProvider());
        Assert.True(
            protection
                .Protect(Guid.NewGuid(), IntegrationConfigSerializer.SerializeUSendit(configuration))
                .Length <= 4000
        );
    }

    private sealed class EnvironmentStub(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "Different.Session.Name";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
