using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Rules;

namespace GabineteFlow.Admin.Domain.Entities;

public sealed class EstablishmentAccess
{
    private EstablishmentAccess() { }

    public EstablishmentAccess(
        Guid id,
        Guid organizationId,
        Guid establishmentId,
        string userId,
        EstablishmentRole role,
        DateTimeOffset now
    )
    {
        Id = CommercialRules.Identifier(id, "Acesso ao estabelecimento");
        OrganizationId = CommercialRules.Identifier(organizationId, "Organização");
        EstablishmentId = CommercialRules.Identifier(establishmentId, "Estabelecimento");
        UserId = CommercialRules.Text(userId, 100, "Identificador de utilizador");
        Role = role;
        Active = true;
        GrantedAt = now.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public Guid OrganizationId { get; private set; }
    public Guid EstablishmentId { get; private set; }
    public string UserId { get; private set; } = "";
    public EstablishmentRole Role { get; private set; }
    public bool Active { get; private set; } = true;
    public int Version { get; private set; } = 1;
    public DateTimeOffset GrantedAt { get; private set; }

    public void Revoke()
    {
        Active = false;
        Version++;
    }

    public void Restore(EstablishmentRole newRole)
    {
        Active = true;
        Role = newRole;
        Version++;
    }
}
