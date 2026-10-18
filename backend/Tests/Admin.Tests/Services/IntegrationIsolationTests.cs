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
    [InlineData(false, IntegrationProvider.USendit)]
    [InlineData(true, IntegrationProvider.USendit)]
    [InlineData(false, IntegrationProvider.Mailgun)]
    [InlineData(true, IntegrationProvider.Mailgun)]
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
        repository.EstablishmentIntegrations.Add(new(estB.Id, connection.Id));
        var service = new AdminApplicationService(repository, TimeProvider.System);

        Task Configure() =>
            provider switch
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
                IntegrationProvider.USendit => service.ConfigureUSenditIntegrationAsync(
                    "operator",
                    orgA.Id,
                    editForeignConnection ? connection.Id : null,
                    new ConfigureUSenditIntegrationRequest("Updated", "unused-key", "unused-user", "Clinic"),
                    [editForeignConnection ? estA.Id : estB.Id],
                    default
                ),
                IntegrationProvider.Mailgun => service.ConfigureMailgunIntegrationAsync(
                    "operator",
                    orgA.Id,
                    editForeignConnection ? connection.Id : null,
                    new ConfigureMailgunIntegrationRequest(
                        "Updated",
                        "unused-key",
                        "example.invalid",
                        "EU",
                        "nobody@example.invalid",
                        "Clinic"
                    ),
                    [editForeignConnection ? estA.Id : estB.Id],
                    default
                ),
                _ => throw new InvalidOperationException("Unexpected provider"),
            };
        await Assert.ThrowsAsync<AdminConflictException>(Configure);

        Assert.Same(connection, Assert.Single(repository.IntegrationConnections));
        Assert.Equal("original", connection.EncryptedConfiguration);
        Assert.Equal(estB.Id, Assert.Single(repository.EstablishmentIntegrations).EstablishmentId);
        Assert.Empty(repository.CommercialAuditEntries);
    }

    [Fact]
    public async Task Configure_and_test_USendit_gateway_successfully()
    {
        var now = DateTimeOffset.UtcNow;
        var repository = new InMemoryAdminRepository();
        var org = new Organization(Guid.NewGuid(), "Clinica Teste", null, null, now);
        var est = new Establishment(Guid.NewGuid(), org.Id, "Gabinete 1", "Europe/Lisbon", now);
        repository.Organizations.Add(org);
        repository.Establishments.Add(est);
        var service = new AdminApplicationService(repository, TimeProvider.System);

        var req = new ConfigureUSenditIntegrationRequest(
            "USendit Central",
            "usendit_live_token_123456",
            "user_clinica",
            "ClinicaSMS"
        );

        var connView = await service.ConfigureUSenditIntegrationAsync(
            "admin-user",
            org.Id,
            null,
            req,
            [est.Id],
            default
        );

        Assert.Equal("USendit Central", connView.Name);
        Assert.Equal(IntegrationProvider.USendit, connView.Provider);
        Assert.Contains("ClinicaSMS", connView.ProviderDetail);
        Assert.Contains("usendit_live_token_123456"[..3], connView.ProviderDetail);

        var testResult = await service.TestUSenditIntegrationAsync(req, default);
        Assert.True(testResult.Success);
        Assert.Contains("ClinicaSMS", testResult.Message);
        Assert.Contains("apenas local", testResult.Message);
        Assert.Contains("nenhuma API externa foi chamada", testResult.Message);
        Assert.Null(testResult.ServerVersion);
    }

    [Fact]
    public async Task Configure_and_test_Mailgun_gateway_successfully()
    {
        var now = DateTimeOffset.UtcNow;
        var repository = new InMemoryAdminRepository();
        var org = new Organization(Guid.NewGuid(), "Clinica Teste", null, null, now);
        var est = new Establishment(Guid.NewGuid(), org.Id, "Gabinete 1", "Europe/Lisbon", now);
        repository.Organizations.Add(org);
        repository.Establishments.Add(est);
        var service = new AdminApplicationService(repository, TimeProvider.System);

        var req = new ConfigureMailgunIntegrationRequest(
            "Mailgun Transacional",
            "key-999888777666555",
            "mg.clinica.pt",
            "EU",
            "notificacoes@mg.clinica.pt",
            "Clinica Médica"
        );

        var connView = await service.ConfigureMailgunIntegrationAsync(
            "admin-user",
            org.Id,
            null,
            req,
            [est.Id],
            default
        );

        Assert.Equal("Mailgun Transacional", connView.Name);
        Assert.Equal(IntegrationProvider.Mailgun, connView.Provider);
        Assert.Contains("mg.clinica.pt", connView.ProviderDetail);
        Assert.Contains("EU", connView.ProviderDetail);

        var testResult = await service.TestMailgunIntegrationAsync(req, default);
        Assert.True(testResult.Success);
        Assert.Contains("mg.clinica.pt", testResult.Message);
        Assert.Contains("Europa", testResult.Message);
        Assert.Contains("apenas local", testResult.Message);
        Assert.Contains("nenhuma API externa foi chamada", testResult.Message);
        Assert.Null(testResult.ServerVersion);
    }
}
