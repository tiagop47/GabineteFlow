namespace GabineteFlow.Domain.Entities;

public sealed class Clinic
{
    private Clinic() { }

    public Clinic(Guid id, string name, string timeZone = "Europe/Lisbon")
    {
        Id = Rules.Identifier(id, "Gabinete");
        Update(name, timeZone);
    }

    public Guid Id { get; private set; }
    public string Name { get; private set; } = "";
    public string TimeZone { get; private set; } = "Europe/Lisbon";

    public void Update(string name, string timeZone)
    {
        var validName = Rules.Text(name, 100, "Nome do gabinete");
        var validZone = Rules.TimeZone(timeZone);
        Name = validName;
        TimeZone = validZone;
    }
}
