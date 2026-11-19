namespace GabineteFlow.Domain.Entities;

/// <summary>Physical resource of one clinic (e.g. a laser). A service may require it; it is never a staff member.</summary>
public sealed class Equipment : ClinicEntity
{
    public const int PublicDescriptionMaxLength = 300;

    private Equipment() { }

    public Equipment(Guid clinicId, string name, bool published = false, string? publicDescription = null)
        : base(clinicId)
    {
        Name = Rules.Text(name, 100, "Máquina");
        Published = published;
        PublicDescription = ValidDescription(publicDescription);
    }

    public string Name { get; private set; } = "";
    public bool Active { get; private set; } = true;

    /// <summary>Shown on the public homepage only when explicitly published (and active).</summary>
    public bool Published { get; private set; }
    public string? PublicDescription { get; private set; }
    public int Version { get; private set; } = 1;

    public void Update(string name, bool active) => Update(name, active, Published, PublicDescription);

    public void Update(string name, bool active, bool published, string? publicDescription)
    {
        var text = ValidDescription(publicDescription);
        Name = Rules.Text(name, 100, "Máquina");
        Active = active;
        Published = published;
        PublicDescription = text;
        Version++;
    }

    private static string? ValidDescription(string? value) =>
        Rules.PlainText(value, PublicDescriptionMaxLength, "Descrição pública");
}
