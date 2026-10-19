namespace GabineteFlow.Domain.Entities;

public sealed class StaffMember
{
    private StaffMember() { }

    public StaffMember(Guid organizationId, string userId, string name, int transferBufferMinutes = 0)
    {
        OrganizationId = Rules.Identifier(organizationId, "Organização");
        UserId = Rules.Text(userId, 450, "Utilizador");
        Change(name, true, transferBufferMinutes);
    }

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid OrganizationId { get; private set; }
    public string UserId { get; private set; } = "";
    public string Name { get; private set; } = "";
    public bool Active { get; private set; }
    public int TransferBufferMinutes { get; private set; }
    public int Version { get; private set; }

    public void Change(string name, bool active, int transferBufferMinutes)
    {
        if (transferBufferMinutes is < 0 or > 180)
            throw new Exceptions.DomainException("A deslocação deve estar entre 0 e 180 minutos.");
        Name = Rules.Text(name, 100, "Colaborador");
        Active = active;
        TransferBufferMinutes = transferBufferMinutes;
        Version++;
    }
}
