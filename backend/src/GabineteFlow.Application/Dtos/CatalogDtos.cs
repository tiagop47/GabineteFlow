namespace GabineteFlow.Application.Dtos;

public sealed record UpdatePatient(string Name, string? Email, string? Phone, string? TaxNumber, int Version)
{
    private DateOnly? birthDate;
    public DateOnly? BirthDate
    {
        get => birthDate;
        init
        {
            birthDate = value;
            BirthDateSpecified = true;
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool BirthDateSpecified { get; private init; }
}

public sealed record UpdateService(string Name, int DurationMinutes, decimal Price, Guid? TypeId, int Version)
{
    // Omitted keeps the current machine, so older clients cannot remove it by accident; null removes it.
    private Guid? equipmentId;
    public Guid? EquipmentId
    {
        get => equipmentId;
        init
        {
            equipmentId = value;
            EquipmentIdSpecified = true;
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool EquipmentIdSpecified { get; private init; }
}

public sealed record UpdatePractitioner(string Name, Guid? TypeId, int Version);

public sealed record CatalogTypeView(Guid Id, string Kind, string Name, int Version);

public sealed record CreateCatalogType(string Kind, string Name);

public sealed record UpdateCatalogType(string Name, int Version);
