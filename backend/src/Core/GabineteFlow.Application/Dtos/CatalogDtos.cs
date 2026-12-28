using System.Text.Json.Serialization;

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
    public bool? OccupiesPractitioner { get; init; }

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

    // Same rule for the description: omitted keeps it, null or empty clears it.
    private string? description;
    public string? Description
    {
        get => description;
        init
        {
            description = value;
            DescriptionSpecified = true;
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool DescriptionSpecified { get; private init; }
}

public sealed record UpdatePractitioner(string Name, Guid? TypeId, int Version);

public sealed record CatalogTypeView(
    Guid Id,
    string Kind,
    string Name,
    int Version,
    bool Active = true,
    string? Description = null
);

public sealed record CreateCatalogType(string Kind, string Name, string? Description = null);

public sealed record UpdateCatalogType(string Name, int Version)
{
    // Omitted keeps the current description; null or empty clears it.
    private string? description;
    public string? Description
    {
        get => description;
        init
        {
            description = value;
            DescriptionSpecified = true;
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool DescriptionSpecified { get; private init; }
}

/// <summary>Activates or archives a catalogue record; the version guards against stale screens.</summary>
public sealed record ChangeActive([property: JsonRequired] bool Active, [property: JsonRequired] int Version);
