using GabineteFlow.Domain;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Communications;

/// <summary>What one patient chose, kept by the communications module (not on the patient record).
/// Without a row, notices about the patient's appointments and the birthday SMS go and promotion does not; in a row,
/// off means refused. The birthday has its own choice: an unticked campaign box is not a refusal of it.</summary>
internal sealed class CommunicationPreferences
{
    private CommunicationPreferences() { }

    public CommunicationPreferences(Guid organizationId, Guid patientId)
    {
        OrganizationId = Rules.Identifier(organizationId, "Organização");
        PatientId = Rules.Identifier(patientId, "Paciente");
    }

    public Guid OrganizationId { get; private set; }
    public Guid PatientId { get; private set; }
    public bool TransactionalSmsAllowed { get; private set; }
    public bool TransactionalEmailAllowed { get; private set; }
    public bool PromotionalSmsConsent { get; private set; }
    public bool PromotionalEmailConsent { get; private set; }
    public bool BirthdaySmsAllowed { get; private set; } = true;
    public DateTimeOffset? UpdatedAt { get; private set; }
    public string? UpdatedBy { get; private set; }
    public int Version { get; private set; } = 1;

    public void Change(
        bool transactionalSms,
        bool transactionalEmail,
        bool promotionalSms,
        bool promotionalEmail,
        bool birthdaySms,
        bool patientActive,
        DateTimeOffset at,
        string actorId
    )
    {
        if (
            !patientActive
            && (transactionalSms || transactionalEmail || promotionalSms || promotionalEmail || birthdaySms)
        )
        {
            throw new DomainException("Não é possível autorizar comunicações para um paciente inativo.");
        }

        TransactionalSmsAllowed = transactionalSms;
        TransactionalEmailAllowed = transactionalEmail;
        PromotionalSmsConsent = promotionalSms;
        PromotionalEmailConsent = promotionalEmail;
        BirthdaySmsAllowed = birthdaySms;
        UpdatedAt = at.ToUniversalTime();
        UpdatedBy = Rules.Text(actorId, 450, "Utilizador");
        Version++;
    }

    /// <summary>Erasure or opposition: every authorization withdrawn.</summary>
    public void WithdrawAll(DateTimeOffset at, string actorId)
    {
        Change(false, false, false, false, false, true, at, actorId);
    }
}
