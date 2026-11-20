using GabineteFlow.Admin.Domain.Rules;

namespace GabineteFlow.Admin.Domain.Entities;

public sealed class Establishment
{
    private Establishment() { }

    public Establishment(Guid id, Guid organizationId, string name, string timeZone, DateTimeOffset now)
    {
        Id = CommercialRules.Identifier(id, "Estabelecimento");
        OrganizationId = CommercialRules.Identifier(organizationId, "Organização");
        Name = CommercialRules.Text(name, 100, "Nome do estabelecimento");
        TimeZone = CommercialRules.TimeZone(timeZone);
        Active = true;
        CreatedAt = now.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public Guid OrganizationId { get; private set; }
    public string Name { get; private set; } = "";
    public string TimeZone { get; private set; } = "Europe/Lisbon";
    public bool Active { get; private set; } = true;
    public DateTimeOffset CreatedAt { get; private set; }
    public int Version { get; private set; } = 1;

    public void UpdateDetails(string name, string timeZone)
    {
        Name = CommercialRules.Text(name, 100, "Nome do estabelecimento");
        TimeZone = CommercialRules.TimeZone(timeZone);
        Version++;
    }

    public void Deactivate()
    {
        Active = false;
        Version++;
    }

    public void Activate()
    {
        Active = true;
        Version++;
    }
}
