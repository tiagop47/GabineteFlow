namespace GabineteFlow.Application.Dtos;

public sealed record EquipmentView(
    Guid Id,
    string Name,
    bool Active,
    int Version,
    bool Published = false,
    string? PublicDescription = null
);

public sealed record CreateEquipment(string Name, bool Published = false, string? PublicDescription = null);

public sealed record UpdateEquipment(string Name, bool Active, int Version)
{
    // Omitted keeps the current value, so older clients cannot unpublish or clear it by accident.
    private bool? published;
    public bool? Published
    {
        get => published;
        init
        {
            published = value;
            PublishedSpecified = true;
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool PublishedSpecified { get; private init; }

    private string? publicDescription;
    public string? PublicDescription
    {
        get => publicDescription;
        init
        {
            publicDescription = value;
            PublicDescriptionSpecified = true;
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool PublicDescriptionSpecified { get; private init; }
}
