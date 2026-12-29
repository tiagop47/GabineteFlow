using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Rules;

namespace GabineteFlow.Admin.Domain.Entities;

public sealed class Organization
{
    private Organization() { }

    public Organization(Guid id, string legalName, string? tradeName, string? vatNumber, DateTimeOffset now)
    {
        Id = CommercialRules.Identifier(id, "Organização");
        LegalName = CommercialRules.Text(legalName, 150, "Denominação legal");
        TradeName = CommercialRules.Optional(tradeName, 150, "Nome comercial");
        VatNumber = CommercialRules.Optional(vatNumber, 30, "NIF");
        Status = OrganizationStatus.Active;
        CreatedAt = now.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public string LegalName { get; private set; } = "";
    public string? TradeName { get; private set; }
    public string? VatNumber { get; private set; }
    public OrganizationStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public int Version { get; private set; } = 1;

    // Platform support shown in the app to whoever manages the company; null when not configured.
    public string? SupportDisplayName { get; private set; }
    public string? SupportPhone { get; private set; }
    public string? SupportWhatsApp { get; private set; }
    public string? SupportEmail { get; private set; }
    public string? SupportSchedule { get; private set; }

    /// <summary>All fields empty clears the contact. Otherwise a name and at least one channel are required.</summary>
    public void UpdateSupportContact(
        string? displayName,
        string? phone,
        string? whatsApp,
        string? email,
        string? schedule
    )
    {
        if (new[] { displayName, phone, whatsApp, email, schedule }.All(string.IsNullOrWhiteSpace))
        {
            SupportDisplayName = SupportPhone = SupportWhatsApp = SupportEmail = SupportSchedule = null;
            Version++;
            return;
        }

        var name = SupportContactRules.DisplayName(displayName);
        var normalizedPhone = SupportContactRules.Phone(phone, "Telefone do suporte");
        var normalizedWhatsApp = SupportContactRules.Phone(whatsApp, "WhatsApp do suporte");
        var normalizedEmail = SupportContactRules.Email(email);
        var normalizedSchedule = SupportContactRules.Schedule(schedule);
        if (normalizedPhone is null && normalizedWhatsApp is null && normalizedEmail is null)
        {
            throw new Exceptions.AdminDomainException(
                "Contacto de suporte: indique pelo menos telefone, WhatsApp ou email."
            );
        }

        SupportDisplayName = name;
        SupportPhone = normalizedPhone;
        SupportWhatsApp = normalizedWhatsApp;
        SupportEmail = normalizedEmail;
        SupportSchedule = normalizedSchedule;
        Version++;
    }

    public void UpdateDetails(string legalName, string? tradeName, string? vatNumber)
    {
        LegalName = CommercialRules.Text(legalName, 150, "Denominação legal");
        TradeName = CommercialRules.Optional(tradeName, 150, "Nome comercial");
        VatNumber = CommercialRules.Optional(vatNumber, 30, "NIF");
        Version++;
    }

    public void Suspend()
    {
        Status = OrganizationStatus.Suspended;
        Version++;
    }

    public void Reactivate()
    {
        Status = OrganizationStatus.Active;
        Version++;
    }

    public void Archive()
    {
        Status = OrganizationStatus.Archived;
        Version++;
    }
}
