namespace GabineteFlow.Domain.Entities;

public sealed class CatalogType : ClinicEntity
{
    private CatalogType() { }

    public CatalogType(Guid clinicId, string kind, string name)
        : base(clinicId)
    {
        if (kind is not ("Service" or "Practitioner"))
            throw new Exceptions.DomainException("Tipo de catálogo inválido.");
        Kind = kind;
        Name = Rules.Text(name, 100, "Tipo");
    }

    public string Kind { get; private set; } = "";
    public string Name { get; private set; } = "";
    public int Version { get; private set; } = 1;

    public void Rename(string name)
    {
        Name = Rules.Text(name, 100, "Tipo");
        Version++;
    }
}
