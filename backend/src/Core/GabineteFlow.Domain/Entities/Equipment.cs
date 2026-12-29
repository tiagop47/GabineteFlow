using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

/// <summary>Physical resource of one clinic (e.g. a laser). A service may require it; it is never a staff member.</summary>
public sealed class Equipment : ClinicEntity
{
    public const int PublicDescriptionMaxLength = 300;
    public const int MaxCleanupMinutes = 60;

    private Equipment() { }

    public Equipment(
        Guid clinicId,
        string name,
        bool published = false,
        string? publicDescription = null,
        bool inMaintenance = false,
        int cleanupMinutes = 0
    )
        : base(clinicId)
    {
        Name = Rules.Text(name, 100, "Máquina");
        Published = published;
        PublicDescription = ValidDescription(publicDescription);
        InMaintenance = inMaintenance;
        CleanupMinutes = ValidateCleanupMinutes(cleanupMinutes);
    }

    public string Name { get; private set; } = "";
    public bool Active { get; private set; } = true;

    /// <summary>Blocks new bookings while repairs happen; existing appointments stay untouched.</summary>
    public bool InMaintenance { get; private set; }

    public int CleanupMinutes { get; private set; }

    /// <summary>Shown on the public homepage only when explicitly published (and active).</summary>
    public bool Published { get; private set; }

    public string? PublicDescription { get; private set; }
    public int Version { get; private set; } = 1;

    public void Update(string name, bool active)
    {
        Update(name, active, Published, PublicDescription, InMaintenance);
    }

    public void Update(
        string name,
        bool active,
        bool published,
        string? publicDescription,
        bool inMaintenance = false,
        int? cleanupMinutes = null
    )
    {
        if (!active && inMaintenance)
        {
            throw new DomainException("Um equipamento inativo não pode ficar em manutenção.");
        }

        var text = ValidDescription(publicDescription);
        var cleanup = ValidateCleanupMinutes(cleanupMinutes ?? CleanupMinutes);
        Name = Rules.Text(name, 100, "Máquina");
        Active = active;
        Published = published;
        PublicDescription = text;
        InMaintenance = inMaintenance;
        CleanupMinutes = cleanup;
        Version++;
    }

    public static int ValidateCleanupMinutes(int minutes)
    {
        if (minutes is < 0 or > MaxCleanupMinutes)
        {
            throw new DomainException(
                $"O tempo de limpeza deve estar entre 0 e {MaxCleanupMinutes} minutos."
            );
        }

        return minutes;
    }

    private static string? ValidDescription(string? value)
    {
        return Rules.PlainText(value, PublicDescriptionMaxLength, "Descrição pública");
    }
}
