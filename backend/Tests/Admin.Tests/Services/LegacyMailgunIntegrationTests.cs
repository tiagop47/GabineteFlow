using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Tests.Fakes;

namespace GabineteFlow.Admin.Tests.Services;

// Rows stored before the Mailgun → Resend migration keep loading and display as legacy;
// nothing may reinterpret or drop them.
public sealed class LegacyMailgunIntegrationTests
{
    [Fact]
    public void Stored_mailgun_provider_value_still_deserializes()
    {
        Assert.True(Enum.TryParse<IntegrationProvider>("Mailgun", out var parsed));
        Assert.Equal(IntegrationProvider.Mailgun, parsed);
        Assert.Equal("Mailgun", parsed.ToString());
        Assert.Equal(3, (int)parsed);
    }

    [Fact]
    public async Task Historical_mailgun_integration_lists_as_legacy_without_effect()
    {
        var repository = new InMemoryAdminRepository();
        var organizationId = Guid.NewGuid();
        repository.Organizations.Add(
            new Organization(organizationId, "Org Legada", null, null, DateTimeOffset.UtcNow)
        );
        repository.IntegrationConnections.Add(
            new IntegrationConnection(
                Guid.NewGuid(),
                organizationId,
                "Email antigo",
                IntegrationProvider.Mailgun,
                "encrypted-legacy-payload",
                DateTimeOffset.UtcNow
            )
        );

        var service = new IntegrationAdminService(
            repository,
            repository,
            repository,
            repository,
            repository,
            TimeProvider.System
        );
        var items = await service.ListIntegrationsAsync(default);

        var item = Assert.Single(items);
        Assert.Equal(IntegrationProvider.Mailgun, item.Provider);
        Assert.Contains("Resend", item.ProviderDetail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("api_key", item.ProviderDetail, StringComparison.OrdinalIgnoreCase);
    }
}
