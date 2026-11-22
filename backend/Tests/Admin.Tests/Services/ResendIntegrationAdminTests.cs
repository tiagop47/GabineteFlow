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
    ) => new(repository, TimeProvider.System, secretProtection: Protection, configuration: configuration);

    private static InMemoryAdminRepository RepositoryWithOrganization(out Guid organizationId)
    {
        var repository = new InMemoryAdminRepository();
        organizationId = Guid.NewGuid();
        repository.Organizations.Add(
            new Organization(organizationId, "Clínica Resend", null, null, DateTimeOffset.UtcNow)
        );
        return repository;
    }

    private static ConfigureResendIntegrationRequest Request(string? baseUrl) =>
        new("Resend", "re_teste123", "no-reply@exemplo.pt", BaseUrl: baseUrl);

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
}
