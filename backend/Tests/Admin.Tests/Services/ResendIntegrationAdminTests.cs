using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Admin.Tests.Fakes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;

namespace GabineteFlow.Admin.Tests.Services;

// The stored Resend.BaseUrl is only a display/transport hint: the Admin form may never authorize an
// arbitrary host. Only api.resend.com or the platform-configured Resend:BaseUrl host is accepted,
// mirroring the transport allowlist of ExternalHttpSafety.
public sealed class ResendIntegrationAdminTests
{
    private static readonly IntegrationSecretProtection Protection = new(
        new EphemeralDataProtectionProvider()
    );

    private static IntegrationAdminService Service(
        InMemoryAdminRepository repository,
        IConfiguration? configuration = null
    )
    {
        return new IntegrationAdminService(
            repository,
            repository,
            repository,
            repository,
            repository,
            TimeProvider.System,
            secretProtection: Protection,
            configuration: configuration
        );
    }

    private static InMemoryAdminRepository RepositoryWithOrganization(out Guid organizationId)
    {
        var repository = new InMemoryAdminRepository();
        organizationId = Guid.NewGuid();
        repository.Organizations.Add(
            new Organization(organizationId, "Clínica Resend", null, null, DateTimeOffset.UtcNow)
        );
        return repository;
    }

    private static ConfigureResendIntegrationRequest Request(string? baseUrl)
    {
        return new ConfigureResendIntegrationRequest(
            "Resend",
            "re_teste123",
            "no-reply@exemplo.pt",
            BaseUrl: baseUrl
        );
    }

    [Theory]
    [InlineData("")]
    [InlineData("re_replacement")]
    public async Task Unreadable_configuration_cannot_preserve_blank_webhook_secret(string apiKey)
    {
        var repository = RepositoryWithOrganization(out var organizationId);
        var otherProtection = new IntegrationSecretProtection(new EphemeralDataProtectionProvider());
        var encrypted = otherProtection.Protect(
            organizationId,
            IntegrationConfigSerializer.SerializeResend(
                new ResendConnectionConfig(
                    "re_original",
                    "test@example.test",
                    WebhookSigningSecret: "whsec_AQIDBA=="
                )
            ),
            IntegrationProvider.Resend
        );
        var stored = new IntegrationConnection(
            Guid.NewGuid(),
            organizationId,
            "Original",
            IntegrationProvider.Resend,
            encrypted,
            DateTimeOffset.UtcNow
        );
        repository.IntegrationConnections.Add(stored);
        var error = await Assert.ThrowsAsync<AdminConflictException>(() =>
            Service(repository)
                .ConfigureResendIntegrationAsync(
                    "actor",
                    organizationId,
                    stored.Id,
                    new ConfigureResendIntegrationRequest(
                        "Changed",
                        apiKey,
                        "new@example.test",
                        WebhookSigningSecret: ""
                    ),
                    default
                )
        );
        Assert.Contains("não foi possível", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(encrypted, stored.EncryptedConfiguration);
        Assert.Equal("Original", stored.Name);
        Assert.Empty(repository.CommercialAuditEntries);
    }

    [Fact]
    public async Task Arbitrary_https_host_is_rejected_by_admin_validation()
    {
        var repository = RepositoryWithOrganization(out var organizationId);
        var service = Service(repository);

        var error = await Assert.ThrowsAsync<AdminConflictException>(() =>
            service.ConfigureResendIntegrationAsync(
                "admin",
                organizationId,
                null,
                Request("https://evil.example.com"),
                default
            )
        );
        Assert.Contains("api.resend.com", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(repository.IntegrationConnections);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://api.resend.com")]
    [InlineData("https://api.resend.com/")]
    public async Task Resend_api_host_and_empty_endpoint_are_accepted(string? baseUrl)
    {
        var repository = RepositoryWithOrganization(out var organizationId);
        var service = Service(repository);

        var created = await service.ConfigureResendIntegrationAsync(
            "admin",
            organizationId,
            null,
            Request(baseUrl),
            default
        );

        Assert.Equal(IntegrationProvider.Resend, created.Provider);
        var stored = Assert.Single(repository.IntegrationConnections);
        Assert.StartsWith(IntegrationSecretProtection.ResendPrefix, stored.EncryptedConfiguration);
    }

    [Fact]
    public async Task Platform_configured_base_url_host_is_accepted_but_no_other_host_is()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?> { ["Resend:BaseUrl"] = "https://resend.internal.example" }
            )
            .Build();
        var repository = RepositoryWithOrganization(out var organizationId);
        var service = Service(repository, configuration);

        var created = await service.ConfigureResendIntegrationAsync(
            "admin",
            organizationId,
            null,
            Request("https://resend.internal.example"),
            default
        );
        Assert.Equal(IntegrationProvider.Resend, created.Provider);

        var other = RepositoryWithOrganization(out var otherOrganizationId);
        var otherService = Service(other, configuration);
        await Assert.ThrowsAsync<AdminConflictException>(() =>
            otherService.ConfigureResendIntegrationAsync(
                "admin",
                otherOrganizationId,
                null,
                Request("https://evil.example.com"),
                default
            )
        );
    }

    [Fact]
    public async Task Non_https_endpoint_is_rejected()
    {
        var repository = RepositoryWithOrganization(out var organizationId);
        var service = Service(repository);

        await Assert.ThrowsAsync<AdminConflictException>(() =>
            service.ConfigureResendIntegrationAsync(
                "admin",
                organizationId,
                null,
                Request("http://api.resend.com"),
                default
            )
        );
    }

    [Theory]
    [InlineData("https://user:pass@api.resend.com")]
    [InlineData("https://api.resend.com:8443")]
    [InlineData("https://api.resend.com?x=1")]
    [InlineData("https://api.resend.com#frag")]
    [InlineData("https://api.resend.com/evil")]
    [InlineData("https://api.resend.com/v1/")]
    public async Task Resend_base_url_rejects_userinfo_query_fragment_non_default_port_and_non_root_path(
        string baseUrl
    )
    {
        var repository = RepositoryWithOrganization(out var organizationId);
        var service = Service(repository);

        await Assert.ThrowsAsync<AdminConflictException>(() =>
            service.ConfigureResendIntegrationAsync("admin", organizationId, null, Request(baseUrl), default)
        );
        Assert.Empty(repository.IntegrationConnections);
    }

    [Fact]
    public async Task Updating_resend_with_blank_secrets_preserves_stored_api_key_and_webhook_secret_without_auditing_secrets()
    {
        var repository = RepositoryWithOrganization(out var organizationId);
        var service = Service(repository);
        var webhookSecret = "whsec_" + Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });

        var created = await service.ConfigureResendIntegrationAsync(
            "admin",
            organizationId,
            null,
            new ConfigureResendIntegrationRequest(
                "Resend Principal",
                "re_secret_original_123",
                "no-reply@exemplo.pt",
                "Clínica",
                "apoio@exemplo.pt",
                "https://api.resend.com/",
                webhookSecret
            ),
            default
        );

        var updated = await service.ConfigureResendIntegrationAsync(
            "admin",
            organizationId,
            created.Id,
            new ConfigureResendIntegrationRequest(
                "Resend Atualizado",
                "",
                "geral@exemplo.pt",
                "Nova Clínica",
                null,
                null,
                ""
            ),
            default
        );

        Assert.Equal("Resend Atualizado", updated.Name);
        Assert.True(updated.HasResendWebhookSigningSecret);
        var stored = Assert.Single(repository.IntegrationConnections);
        var config = IntegrationConfigSerializer.DeserializeResend(
            stored.EncryptedConfiguration,
            organizationId,
            Protection
        );
        Assert.NotNull(config);
        Assert.Equal("re_secret_original_123", config.ApiKey);
        Assert.Equal(webhookSecret, config.WebhookSigningSecret);
        Assert.Equal("geral@exemplo.pt", config.FromEmail);
        Assert.Equal("Nova Clínica", config.FromName);
        Assert.Null(config.ReplyTo);
        Assert.Contains(repository.CommercialAuditEntries, e => e.Action == "Integration.ResendCreated");
        Assert.Contains(repository.CommercialAuditEntries, e => e.Action == "Integration.ResendUpdated");
        Assert.All(
            repository.CommercialAuditEntries,
            e =>
            {
                Assert.DoesNotContain("re_secret_original_123", e.Details ?? "");
                Assert.DoesNotContain(webhookSecret, e.Details ?? "");
            }
        );
    }

    [Fact]
    public async Task Resend_rejects_invalid_credentials_addresses_svix_secret_and_duplicate_active_connection()
    {
        var repository = RepositoryWithOrganization(out var organizationId);
        var service = Service(repository);

        await Assert.ThrowsAsync<AdminConflictException>(() =>
            service.ConfigureResendIntegrationAsync(
                "admin",
                organizationId,
                null,
                new ConfigureResendIntegrationRequest("R", "invalid_key", "a@b.pt"),
                default
            )
        );
        await Assert.ThrowsAsync<AdminConflictException>(() =>
            service.ConfigureResendIntegrationAsync(
                "admin",
                organizationId,
                null,
                new ConfigureResendIntegrationRequest("R", "re_123", "not-an-email"),
                default
            )
        );
        await Assert.ThrowsAsync<AdminConflictException>(() =>
            service.ConfigureResendIntegrationAsync(
                "admin",
                organizationId,
                null,
                new ConfigureResendIntegrationRequest("R", "re_123", "a@b.pt", ReplyTo: "bad-reply"),
                default
            )
        );
        await Assert.ThrowsAsync<AdminConflictException>(() =>
            service.ConfigureResendIntegrationAsync(
                "admin",
                organizationId,
                null,
                new ConfigureResendIntegrationRequest(
                    "R",
                    "re_123",
                    "a@b.pt",
                    WebhookSigningSecret: "whsec_not-valid-base64!!!"
                ),
                default
            )
        );

        await service.ConfigureResendIntegrationAsync("admin", organizationId, null, Request(null), default);

        var duplicate = await Assert.ThrowsAsync<AdminConflictException>(() =>
            service.ConfigureResendIntegrationAsync("admin", organizationId, null, Request(null), default)
        );
        Assert.Contains("já tem uma conta Resend", duplicate.Message);
    }
}
