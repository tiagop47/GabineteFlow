using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

public sealed class Patient
{
    private Patient() { }

    public Patient(
        Guid organizationId,
        string name,
        DateTimeOffset createdAt,
        string? email = null,
        string? phone = null,
        string? taxNumber = null,
        DateOnly? birthDate = null
    )
    {
        OrganizationId = Rules.Identifier(organizationId, "Organização");
        Name = Rules.Text(name, 100, "Nome");
        Email = Rules.Email(email);
        Phone = Rules.Optional(phone, 30, "Telefone");
        TaxNumber = NormalizeTaxNumber(taxNumber);
        CreatedAt = createdAt.ToUniversalTime();
        BirthDate = ValidBirthDate(birthDate, DateOnly.FromDateTime(CreatedAt.UtcDateTime));
    }

    public int Version { get; private set; } = 1;
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid OrganizationId { get; private set; }

    public static string? NormalizeTaxNumber(string? value)
    {
        var text = Rules.Optional(value, 30, "NIF");
        if (text is null)
            return null;
        text = string.Concat(text.Where(c => !char.IsWhiteSpace(c) && c is not ('-' or '.' or '/')))
            .ToUpperInvariant();
        return text.Length == 0 ? null : text;
    }

    public string Name { get; private set; } = "";
    public string? Email { get; private set; }
    public string? Phone { get; private set; }
    public string? TaxNumber { get; private set; }
    public DateOnly? BirthDate { get; private set; }
    public bool Active { get; private set; } = true;
    public bool IsAnonymized { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public void Update(string name, string? email, string? phone, string? taxNumber)
    {
        if (IsAnonymized)
            throw new DomainException("Não é possível voltar a identificar um paciente anonimizado.");
        Name = Rules.Text(name, 100, "Nome");
        Email = Rules.Email(email);
        Phone = Rules.Optional(phone, 30, "Telefone");
        TaxNumber = NormalizeTaxNumber(taxNumber);
        Version++;
    }

    public void ApplyXdContact(XdContactField field, string value)
    {
        if (IsAnonymized)
            throw new DomainException("Não é possível voltar a identificar um paciente anonimizado.");
        if (field == XdContactField.Phone)
            Phone = Rules.Optional(value, 30, "Telefone");
        else
            Email = Rules.Email(value);
        Version++;
    }

    public void Deactivate()
    {
        if (!Active)
            return;
        Active = false;
        Version++;
    }

    public void ChangeBirthDate(DateOnly? birthDate, DateOnly today)
    {
        if (IsAnonymized)
            throw new DomainException("Não é possível voltar a identificar um paciente anonimizado.");
        BirthDate = ValidBirthDate(birthDate, today);
        Version++;
    }

    private static DateOnly? ValidBirthDate(DateOnly? value, DateOnly today) =>
        value > today ? throw new DomainException("A data de nascimento não pode ser futura.") : value;

    /// <summary>Removes direct identifiers while retaining the owner of clinical and financial history.
    /// The caller also erases linked message copies and withdraws communication authorizations.</summary>
    public void Anonymize(string placeholderName)
    {
        Name = Rules.Text(placeholderName, 100, "Nome");
        Email = null;
        Phone = null;
        TaxNumber = null;
        BirthDate = null;
        Active = false;
        IsAnonymized = true;
        Version++;
    }
}
