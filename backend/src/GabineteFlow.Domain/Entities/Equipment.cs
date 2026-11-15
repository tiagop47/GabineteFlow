namespace GabineteFlow.Domain.Entities;

/// <summary>Physical resource of one clinic (e.g. a laser). A service may require it; it is never a staff member.</summary>
public sealed class Equipment : ClinicEntity
{
    private Equipment() { }

    public Equipment(Guid clinicId, string name)
        : base(clinicId)
    {
        Name = Rules.Text(name, 100, "Máquina");
    }

    public string Name { get; private set; } = "";
    public bool Active { get; private set; } = true;
    public int Version { get; private set; } = 1;

    public void Update(string name, bool active)
    {
        Name = Rules.Text(name, 100, "Máquina");
        Active = active;
        Version++;
    }
}
