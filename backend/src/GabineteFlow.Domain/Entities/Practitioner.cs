namespace GabineteFlow.Domain.Entities;

public sealed class Practitioner : ClinicEntity
{
    private Practitioner() { }

    public Practitioner(Guid clinicId, string name)
        : base(clinicId) => Name = Rules.Text(name, 100, "Profissional");

    public string Name { get; private set; } = "";
    public bool Active { get; private set; } = true;

    public void Deactivate() => Active = false;
}
