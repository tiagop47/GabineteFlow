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
        string? taxNumber = null
    )
    {
        OrganizationId = Rules.Identifier(organizationId, "Organização");
        Name = Rules.Text(name, 100, "Nome");
        Email = Rules.Email(email);
        Phone = Rules.Optional(phone, 30, "Telefone");
        TaxNumber = NormalizeTaxNumber(taxNumber);
        CreatedAt = createdAt.ToUniversalTime();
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
    public bool Active { get; private set; } = true;
    public DateTimeOffset CreatedAt { get; private set; }
    public bool TransactionalSmsAllowed { get; private set; }
    public bool TransactionalEmailAllowed { get; private set; }
    public bool PromotionalSmsConsent { get; private set; }
    public bool PromotionalEmailConsent { get; private set; }
    public DateTimeOffset? CommunicationPreferencesUpdatedAt { get; private set; }
    public string? CommunicationPreferencesUpdatedBy { get; private set; }

    public void UpdateCommunicationPreferences(
        bool transactionalSmsAllowed,
        bool transactionalEmailAllowed,
        bool promotionalSmsConsent,
        bool promotionalEmailConsent,
        DateTimeOffset at,
        string actorId
    )
    {
        if (!Active && (transactionalSmsAllowed || transactionalEmailAllowed || promotionalSmsConsent || promotionalEmailConsent))
            throw new Exceptions.DomainException("Não é possível autorizar comunicações para um paciente inativo.");
        var actor = Rules.Text(actorId, 450, "Utilizador");
        TransactionalSmsAllowed = transactionalSmsAllowed;
        TransactionalEmailAllowed = transactionalEmailAllowed;
        PromotionalSmsConsent = promotionalSmsConsent;
        PromotionalEmailConsent = promotionalEmailConsent;
        CommunicationPreferencesUpdatedAt = at.ToUniversalTime();
        CommunicationPreferencesUpdatedBy = actor;
        Version++;
    }

    public void Update(string name, string? email, string? phone, string? taxNumber)
    {
        Name = Rules.Text(name, 100, "Nome");
        Email = Rules.Email(email);
        Phone = Rules.Optional(phone, 30, "Telefone");
        TaxNumber = NormalizeTaxNumber(taxNumber);
        Version++;
    }

    public void Deactivate() => Active = false;

    /// <summary>Right to erasure: identifying data removed; the row stays so legally retained
    /// clinical and financial records keep a (now anonymous) owner.</summary>
    public void Anonymize(string placeholderName, DateTimeOffset? at = null, string? actorId = null)
    {
        Name = Rules.Text(placeholderName, 100, "Nome");
        Email = null;
        Phone = null;
        TaxNumber = null;
        Active = false;
        TransactionalSmsAllowed = false;
        TransactionalEmailAllowed = false;
        PromotionalSmsConsent = false;
        PromotionalEmailConsent = false;
        if (at.HasValue && actorId is not null)
        {
            CommunicationPreferencesUpdatedAt = at.Value.ToUniversalTime();
            CommunicationPreferencesUpdatedBy = Rules.Text(actorId, 450, "Utilizador");
        }
        Version++;
    }
}
