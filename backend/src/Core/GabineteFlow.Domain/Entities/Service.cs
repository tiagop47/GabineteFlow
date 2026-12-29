using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

public sealed class Service : ClinicEntity
{
    public const int DescriptionMaxLength = 500;

    private Service() { }

    public Service(
        Guid clinicId,
        string name,
        int durationMinutes,
        decimal price,
        Guid? typeId = null,
        Guid? equipmentId = null,
        string? description = null,
        bool occupiesPractitioner = true
    )
        : base(clinicId)
    {
        Name = Rules.Text(name, 100, "Serviço");
        Rules.Duration(durationMinutes);
        Rules.Price(price);
        DurationMinutes = durationMinutes;
        Price = price;
        TypeId = typeId;
        OccupiesPractitioner = ValidateOccupancy(equipmentId, occupiesPractitioner);
        EquipmentId = equipmentId;
        Description = ValidDescription(description);
    }

    public Guid? TypeId { get; private set; }

    /// <summary>Specific machine required for the appointment.</summary>
    public Guid? EquipmentId { get; private set; }

    public bool OccupiesPractitioner { get; private set; } = true;

    public int Version { get; private set; } = 1;

    public string Name { get; private set; } = "";

    /// <summary>Plain text that may appear on the public homepage when the service is published online.</summary>
    public string? Description { get; private set; }

    public int DurationMinutes { get; private set; }
    public decimal Price { get; private set; }
    public bool Active { get; private set; } = true;

    public void ChangePrice(decimal price)
    {
        Rules.Price(price);
        Price = price;
    }

    public void Update(
        string name,
        int durationMinutes,
        decimal price,
        Guid? typeId,
        Guid? equipmentId = null
    )
    {
        Update(name, durationMinutes, price, typeId, equipmentId, Description);
    }

    public void Update(
        string name,
        int durationMinutes,
        decimal price,
        Guid? typeId,
        Guid? equipmentId,
        string? description,
        bool? occupiesPractitioner = null
    )
    {
        Name = Rules.Text(name, 100, "Serviço");
        Rules.Duration(durationMinutes);
        Rules.Price(price);
        var text = ValidDescription(description);
        var blocksPractitioner = ValidateOccupancy(
            equipmentId,
            occupiesPractitioner ?? (equipmentId is null || OccupiesPractitioner)
        );
        DurationMinutes = durationMinutes;
        Price = price;
        TypeId = typeId;
        OccupiesPractitioner = blocksPractitioner;
        EquipmentId = equipmentId;
        Description = text;
        Version++;
    }

    // Existing appointments keep their service; only new bookings and the public page see the change.
    public void Activate()
    {
        Active = true;
        Version++;
    }

    public void Deactivate()
    {
        Active = false;
        Version++;
    }

    private static bool ValidateOccupancy(Guid? equipmentId, bool occupiesPractitioner)
    {
        if (!occupiesPractitioner && equipmentId is null)
        {
            throw new DomainException("Selecione uma máquina para que o serviço ocupe só a máquina.");
        }

        return occupiesPractitioner;
    }

    private static string? ValidDescription(string? value)
    {
        return Rules.PlainText(value, DescriptionMaxLength, "Descrição", true);
    }
}
