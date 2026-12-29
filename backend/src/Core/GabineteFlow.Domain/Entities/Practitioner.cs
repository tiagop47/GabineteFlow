namespace GabineteFlow.Domain.Entities;

public sealed class Practitioner : ClinicEntity
{
    private Practitioner() { }

    public Practitioner(Guid clinicId, string name, Guid? typeId = null)
        : base(clinicId)
    {
        Name = Rules.Text(name, 100, "Profissional");
        TypeId = typeId;
    }

    public Guid? TypeId { get; private set; }

    public int Version { get; private set; } = 1;

    public string Name { get; private set; } = "";
    public bool Active { get; private set; } = true;

    public void Update(string name, Guid? typeId)
    {
        Name = Rules.Text(name, 100, "Profissional");
        TypeId = typeId;
        Version++;
    }

    public void Deactivate()
    {
        Active = false;
    }
}
