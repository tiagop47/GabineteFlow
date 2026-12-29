using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

public sealed class Patient : INonDeletableEntity
{
    private Patient() { }

    public Patient(
        Guid organizationId,
        string name,
        DateTimeOffset createdAt,
        string? email = null,
        string? phone = null,
        string? taxNumber = null,
        DateOnly? birthDate = null,
        DateOnly? today = null
    )
    {
        OrganizationId = Rules.Identifier(organizationId, "Organização");
        Name = Rules.Text(name, 100, "Nome");
        Email = Rules.Email(email);
        Phone = Rules.Optional(phone, 30, "Telefone");
        TaxNumber = NormalizeTaxNumber(taxNumber);
        CreatedAt = createdAt.ToUniversalTime();
        BirthDate = ValidBirthDate(birthDate, today ?? DateOnly.FromDateTime(CreatedAt.UtcDateTime));
    }

    public int Version { get; private set; } = 1;
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid OrganizationId { get; private set; }

    public string Name { get; private set; } = "";
    public string? Email { get; private set; }
    public string? Phone { get; private set; }
    public string? TaxNumber { get; private set; }
    public DateOnly? BirthDate { get; private set; }
    public bool Active { get; private set; } = true;
    public bool IsAnonymized { get; private set; }
    public DateTimeOffset? ArchivedUtc { get; private set; }
    public bool IsArchived => !Active && !IsAnonymized && ArchivedUtc.HasValue;
    public DateTimeOffset CreatedAt { get; private set; }
    public bool CreatedOnline { get; private set; }

    public static Patient CreateOnline(
        Guid organizationId,
        string name,
        DateTimeOffset createdAt,
        string? email,
        string phone
    )
    {
        return new Patient(organizationId, name, createdAt, email, phone) { CreatedOnline = true };
    }

    public static string? NormalizeTaxNumber(string? value)
    {
        var text = Rules.Optional(value, 30, "NIF");
        if (text is null)
        {
            return null;
        }

        text = string.Concat(text.Where(c => !char.IsWhiteSpace(c) && c is not ('-' or '.' or '/')))
            .ToUpperInvariant();
        return text.Length == 0 ? null : text;
    }

    public void Update(string name, string? email, string? phone, string? taxNumber)
    {
        if (IsAnonymized)
        {
            throw new DomainException("Não é possível voltar a identificar um cliente anonimizado.");
        }

        Name = Rules.Text(name, 100, "Nome");
        Email = Rules.Email(email);
        Phone = Rules.Optional(phone, 30, "Telefone");
        TaxNumber = NormalizeTaxNumber(taxNumber);
        Version++;
    }

    public void ApplyXdContact(XdContactField field, string value)
    {
        if (IsAnonymized)
        {
            throw new DomainException("Não é possível voltar a identificar um cliente anonimizado.");
        }

        if (field == XdContactField.Phone)
        {
            Phone = Rules.Optional(value, 30, "Telefone");
        }
        else
        {
            Email = Rules.Email(value);
        }

        Version++;
    }

    public void Deactivate()
    {
        if (!Active)
        {
            return;
        }

        Active = false;
        Version++;
    }

    public bool Archive(DateTimeOffset archivedAt)
    {
        if (IsAnonymized)
        {
            throw new ConflictException("Não é possível arquivar um cliente anonimizado.");
        }

        if (!Active)
        {
            if (ArchivedUtc.HasValue)
            {
                return false;
            }

            throw new ConflictException("Esta ficha já se encontra inativa e não pode ser arquivada.");
        }

        Active = false;
        ArchivedUtc = archivedAt.ToUniversalTime();
        Version++;
        return true;
    }

    public bool Reactivate()
    {
        if (IsAnonymized)
        {
            throw new ConflictException("Não é possível reativar um cliente anonimizado.");
        }

        if (Active)
        {
            return false;
        }

        if (!ArchivedUtc.HasValue)
        {
            throw new ConflictException("Não é possível reativar uma ficha inativa que não foi arquivada.");
        }

        Active = true;
        ArchivedUtc = null;
        Version++;
        return true;
    }

    public void ChangeBirthDate(DateOnly? birthDate, DateOnly today)
    {
        if (IsAnonymized)
        {
            throw new DomainException("Não é possível voltar a identificar um cliente anonimizado.");
        }

        BirthDate = ValidBirthDate(birthDate, today);
        Version++;
    }

    private static DateOnly? ValidBirthDate(DateOnly? value, DateOnly today)
    {
        return value > today ? throw new DomainException("A data de nascimento não pode ser futura.") : value;
    }

    /// <summary>
    ///     Removes direct identifiers while retaining the owner of clinical and financial history.
    ///     The caller also erases linked message copies and withdraws communication authorizations.
    /// </summary>
    public void Anonymize(string placeholderName)
    {
        Name = Rules.Text(placeholderName, 100, "Nome");
        Email = null;
        Phone = null;
        TaxNumber = null;
        BirthDate = null;
        Active = false;
        ArchivedUtc = null;
        IsAnonymized = true;
        Version++;
    }
}
