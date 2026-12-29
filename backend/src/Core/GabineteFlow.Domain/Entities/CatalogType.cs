using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

public sealed class CatalogType : ClinicEntity
{
    public const int DescriptionMaxLength = 300;

    private CatalogType() { }

    public CatalogType(Guid clinicId, string kind, string name, string? description = null)
        : base(clinicId)
    {
        if (kind is not ("Service" or "Practitioner"))
        {
            throw new DomainException("Tipo de catálogo inválido.");
        }

        Kind = kind;
        Name = Rules.Text(name, 100, "Tipo");
        Description = ValidDescription(description);
    }

    public string Kind { get; private set; } = "";
    public string Name { get; private set; } = "";
    public string? Description { get; private set; }

    /// <summary>Archived types stay on the records that already use them but cannot be chosen again.</summary>
    public bool Active { get; private set; } = true;

    public int Version { get; private set; } = 1;

    public void Rename(string name)
    {
        Update(name, Description);
    }

    public void Update(string name, string? description)
    {
        var text = ValidDescription(description);
        Name = Rules.Text(name, 100, "Tipo");
        Description = text;
        Version++;
    }

    public void SetActive(bool active)
    {
        Active = active;
        Version++;
    }

    private static string? ValidDescription(string? value)
    {
        return Rules.PlainText(value, DescriptionMaxLength, "Descrição do tipo");
    }
}
