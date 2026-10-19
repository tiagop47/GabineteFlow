using GabineteFlow.Admin.Domain.Rules;

namespace GabineteFlow.Admin.Domain.Entities;

public sealed class OrganizationLeader
{
    private OrganizationLeader() { }

    public OrganizationLeader(Guid organizationId, string userId)
    {
        OrganizationId = CommercialRules.Identifier(organizationId, "Organização");
        UserId = CommercialRules.Text(userId, 100, "Utilizador");
    }

    public Guid OrganizationId { get; private set; }
    public string UserId { get; private set; } = "";
    public bool Active { get; private set; } = true;
    public int Version { get; private set; } = 1;

    public void SetActive(bool active)
    {
        Active = active;
        Version++;
    }
}
