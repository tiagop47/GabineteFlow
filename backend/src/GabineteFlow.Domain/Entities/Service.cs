namespace GabineteFlow.Domain.Entities;

public sealed class Service : ClinicEntity
{
    private Service() { }

    public Service(Guid clinicId, string name, int durationMinutes, decimal price)
        : base(clinicId)
    {
        Name = Rules.Text(name, 100, "Serviço");
        Rules.Duration(durationMinutes);
        Rules.Price(price);
        DurationMinutes = durationMinutes;
        Price = price;
    }

    public string Name { get; private set; } = "";
    public int DurationMinutes { get; private set; }
    public decimal Price { get; private set; }
    public bool Active { get; private set; } = true;

    public void ChangePrice(decimal price)
    {
        Rules.Price(price);
        Price = price;
    }

    public void Deactivate() => Active = false;
}
