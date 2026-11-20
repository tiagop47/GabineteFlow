using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Rules;

namespace GabineteFlow.Admin.Domain.Entities;

public sealed class Organization
{
    private Organization() { }

    public Organization(Guid id, string legalName, string? tradeName, string? vatNumber, DateTimeOffset now)
    {
        Id = CommercialRules.Identifier(id, "Organização");
        LegalName = CommercialRules.Text(legalName, 150, "Denominação legal");
        TradeName = CommercialRules.Optional(tradeName, 150, "Nome comercial");
        VatNumber = CommercialRules.Optional(vatNumber, 30, "NIF");
        Status = OrganizationStatus.Active;
        CreatedAt = now.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public string LegalName { get; private set; } = "";
    public string? TradeName { get; private set; }
    public string? VatNumber { get; private set; }
    public OrganizationStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public int Version { get; private set; } = 1;

    public void UpdateDetails(string legalName, string? tradeName, string? vatNumber)
    {
        LegalName = CommercialRules.Text(legalName, 150, "Denominação legal");
        TradeName = CommercialRules.Optional(tradeName, 150, "Nome comercial");
        VatNumber = CommercialRules.Optional(vatNumber, 30, "NIF");
        Version++;
    }

    public void Suspend()
    {
        Status = OrganizationStatus.Suspended;
        Version++;
    }

    public void Reactivate()
    {
        Status = OrganizationStatus.Active;
        Version++;
    }

    public void Archive()
    {
        Status = OrganizationStatus.Archived;
        Version++;
    }
}
