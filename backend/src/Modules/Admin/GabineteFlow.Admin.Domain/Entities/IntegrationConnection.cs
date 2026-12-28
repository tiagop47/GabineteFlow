using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Rules;

namespace GabineteFlow.Admin.Domain.Entities;

public sealed class IntegrationConnection
{
    private IntegrationConnection() { }

    public IntegrationConnection(
        Guid id,
        Guid organizationId,
        string name,
        IntegrationProvider provider,
        string encryptedConfiguration,
        DateTimeOffset now
    )
    {
        Id = CommercialRules.Identifier(id, "Ligação de integração");
        OrganizationId = CommercialRules.Identifier(organizationId, "Organização");
        Name = CommercialRules.Text(name, 100, "Nome da ligação");
        Provider = provider;
        EncryptedConfiguration = CommercialRules.Text(encryptedConfiguration, 4000, "Configuração cifrada");
        Status = "Configured";
        CreatedAt = now.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public Guid OrganizationId { get; private set; }
    public string Name { get; private set; } = "";
    public IntegrationProvider Provider { get; private set; }
    public string EncryptedConfiguration { get; private set; } = "";
    public string Status { get; private set; } = "Configured";
    public string? LastError { get; private set; }
    public DateTimeOffset? LastVerifiedAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public int Version { get; private set; } = 1;

    public void Reconfigure(string name, string encryptedConfiguration)
    {
        Name = CommercialRules.Text(name, 100, "Nome da ligação");
        EncryptedConfiguration = CommercialRules.Text(encryptedConfiguration, 4000, "Configuração cifrada");
        Status = "Configured";
        LastError = null;
        LastVerifiedAt = null;
        Version++;
    }

    public void Archive()
    {
        Status = "Archived";
        Version++;
    }

    public void MarkVerified(DateTimeOffset now)
    {
        Status = "Verified";
        LastError = null;
        LastVerifiedAt = now.ToUniversalTime();
        Version++;
    }

    public void MarkFailed(string error, DateTimeOffset now)
    {
        Status = "Error";
        LastError = CommercialRules.Text(error, 1000, "Erro de integração");
        LastVerifiedAt = now.ToUniversalTime();
        Version++;
    }
}

public sealed class EstablishmentIntegration
{
    private EstablishmentIntegration() { }

    public EstablishmentIntegration(Guid establishmentId, Guid integrationConnectionId)
    {
        EstablishmentId = CommercialRules.Identifier(establishmentId, "Estabelecimento");
        IntegrationConnectionId = CommercialRules.Identifier(
            integrationConnectionId,
            "Ligação de integração"
        );
    }

    public Guid EstablishmentId { get; private set; }
    public Guid IntegrationConnectionId { get; private set; }
}
