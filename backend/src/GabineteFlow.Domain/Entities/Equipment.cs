using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

/// <summary>Physical resource of one clinic (e.g. a laser). A service may require it; it is never a staff member.</summary>
public sealed class Equipment : ClinicEntity
{
    public const int PublicDescriptionMaxLength = 300;

    private Equipment() { }

    public Equipment(
        Guid clinicId,
        string name,
        bool published = false,
        string? publicDescription = null,
        bool inMaintenance = false
    )
        : base(clinicId)
    {
        Name = Rules.Text(name, 100, "Máquina");
        Published = published;
        PublicDescription = ValidDescription(publicDescription);
        InMaintenance = inMaintenance;
    }

    public string Name { get; private set; } = "";
    public bool Active { get; private set; } = true;

    /// <summary>Blocks new bookings while repairs happen; existing appointments stay untouched.</summary>
    public bool InMaintenance { get; private set; }

    /// <summary>Shown on the public homepage only when explicitly published (and active).</summary>
    public bool Published { get; private set; }
    public string? PublicDescription { get; private set; }
    public int Version { get; private set; } = 1;

    public void Update(string name, bool active) =>
        Update(name, active, Published, PublicDescription, InMaintenance);

    public void Update(
        string name,
        bool active,
        bool published,
        string? publicDescription,
        bool inMaintenance = false
    )
    {
        if (!active && inMaintenance)
            throw new DomainException("Um equipamento inativo não pode ficar em manutenção.");
        var text = ValidDescription(publicDescription);
        Name = Rules.Text(name, 100, "Máquina");
        Active = active;
        Published = published;
        PublicDescription = text;
        InMaintenance = inMaintenance;
        Version++;
    }

    private static string? ValidDescription(string? value) =>
        Rules.PlainText(value, PublicDescriptionMaxLength, "Descrição pública");
}
