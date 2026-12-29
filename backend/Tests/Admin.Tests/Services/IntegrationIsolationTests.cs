using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Admin.Tests.Fakes;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class IntegrationIsolationTests
{
    [Theory]
    [InlineData(false, IntegrationProvider.Xd)]
    [InlineData(true, IntegrationProvider.Xd)]
    public async Task Cannot_assign_another_organizations_establishment_or_edit_its_connection(
        bool editForeignConnection,
        IntegrationProvider provider
    )
    {
        var now = DateTimeOffset.UtcNow;
        var repository = new InMemoryAdminRepository();
        var orgA = new Organization(Guid.NewGuid(), "Organization A", null, null, now);
        var orgB = new Organization(Guid.NewGuid(), "Organization B", null, null, now);
        var estA = new Establishment(Guid.NewGuid(), orgA.Id, "A", "Europe/Lisbon", now);
        var estB = new Establishment(Guid.NewGuid(), orgB.Id, "B", "Europe/Lisbon", now);
        var connection = new IntegrationConnection(
            Guid.NewGuid(),
            orgB.Id,
            "B connection",
            provider,
            "original",
            now
        );
        repository.Organizations.AddRange([orgA, orgB]);
        repository.Establishments.AddRange([estA, estB]);
        repository.IntegrationConnections.Add(connection);
        repository.EstablishmentIntegrations.Add(new EstablishmentIntegration(estB.Id, connection.Id));
        var service = new AdminApplicationService(repository, TimeProvider.System);

        Task Configure()
        {
            return provider switch
            {
                IntegrationProvider.Xd => service.ConfigureXdIntegrationAsync(
                    "operator",
                    orgA.Id,
                    editForeignConnection ? connection.Id : null,
                    new ConfigureXdIntegrationRequest(
                        "Updated",
                        "localhost",
                        3306,
                        "xd",
                        "reader",
                        "test",
                        1
                    ),
                    [editForeignConnection ? estA.Id : estB.Id],
                    default
                ),
                _ => throw new InvalidOperationException("Unexpected provider"),
            };
        }

        await Assert.ThrowsAsync<AdminConflictException>(Configure);

        Assert.Same(connection, Assert.Single(repository.IntegrationConnections));
        Assert.Equal("original", connection.EncryptedConfiguration);
        Assert.Equal(estB.Id, Assert.Single(repository.EstablishmentIntegrations).EstablishmentId);
        Assert.Empty(repository.CommercialAuditEntries);
    }
}
