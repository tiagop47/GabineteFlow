namespace GabineteFlow.Domain.Entities;

public sealed class Patient : ClinicEntity
{
    private Patient() { }

    public Patient(
        Guid clinicId,
        string name,
        DateTimeOffset createdAt,
        string? email = null,
        string? phone = null,
        string? taxNumber = null
    )
        : base(clinicId)
    {
        Name = Rules.Text(name, 100, "Nome");
        Email = Rules.Email(email);
        Phone = Rules.Optional(phone, 30, "Telefone");
        TaxNumber = Rules.Optional(taxNumber, 30, "NIF");
        CreatedAt = createdAt.ToUniversalTime();
    }

    public string Name { get; private set; } = "";
    public string? Email { get; private set; }
    public string? Phone { get; private set; }
    public string? TaxNumber { get; private set; }
    public bool Active { get; private set; } = true;
    public DateTimeOffset CreatedAt { get; private set; }

    public void Deactivate() => Active = false;
}
