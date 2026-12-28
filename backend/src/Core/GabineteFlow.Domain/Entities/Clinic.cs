namespace GabineteFlow.Domain.Entities;

public sealed class Clinic : INonDeletableEntity
{
    private Clinic() { }

    public Clinic(Guid id, string name, string timeZone = "Europe/Lisbon")
    {
        Id = Rules.Identifier(id, "Gabinete");
        Name = Rules.Text(name, 100, "Nome do gabinete");
        TimeZone = Rules.TimeZone(timeZone);
    }

    public Guid Id { get; private set; }
    public string Name { get; private set; } = "";
    public string TimeZone { get; private set; } = "Europe/Lisbon";
    public int TicketWidthMm { get; private set; } = 80;
    public int Version { get; private set; } = 1;

    public void UpdateTicketWidth(int widthMm)
    {
        if (widthMm is < 40 or > 210)
            throw new GabineteFlow.Domain.Exceptions.DomainException(
                "A largura do talão deve estar entre 40 e 210 mm."
            );
        TicketWidthMm = widthMm;
        Version++;
    }

    public void Update(string name, string timeZone)
    {
        var validName = Rules.Text(name, 100, "Nome do gabinete");
        var validZone = Rules.TimeZone(timeZone);
        Name = validName;
        TimeZone = validZone;
        Version++;
    }
}
