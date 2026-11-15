namespace GabineteFlow.Domain.Entities;

public sealed class Service : ClinicEntity
{
    private Service() { }

    public Service(
        Guid clinicId,
        string name,
        int durationMinutes,
        decimal price,
        Guid? typeId = null,
        Guid? equipmentId = null
    )
        : base(clinicId)
    {
        Name = Rules.Text(name, 100, "Serviço");
        Rules.Duration(durationMinutes);
        Rules.Price(price);
        DurationMinutes = durationMinutes;
        Price = price;
        TypeId = typeId;
        EquipmentId = equipmentId;
    }

    public Guid? TypeId { get; private set; }

    /// <summary>Specific machine that must be free for the whole appointment, besides the practitioner.</summary>
    public Guid? EquipmentId { get; private set; }

    public int Version { get; private set; } = 1;

    public string Name { get; private set; } = "";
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
        Name = Rules.Text(name, 100, "Serviço");
        Rules.Duration(durationMinutes);
        Rules.Price(price);
        DurationMinutes = durationMinutes;
        Price = price;
        TypeId = typeId;
        EquipmentId = equipmentId;
        Version++;
    }

    public void Deactivate() => Active = false;
}
