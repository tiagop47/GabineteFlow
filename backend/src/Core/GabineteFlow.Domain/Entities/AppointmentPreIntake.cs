using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

/// <summary>
///     Clinical pre-intake (RGPD art. 9) of one online-booking appointment, filled by the patient in the
///     portal. The four clinical fields exist only while Status is Submitted; revocation, anonymization and
///     retention purge clear them in place (a CHECK constraint enforces it in the database).
/// </summary>
public sealed class AppointmentPreIntake : ClinicEntity
{
    public const string ConsentVersionV1 = "pre-intake-art9-v1";

    private AppointmentPreIntake() { }

    public AppointmentPreIntake(
        Guid clinicId,
        Guid organizationId,
        Guid appointmentId,
        Guid patientId,
        string? portalRequestOwnerId
    )
        : base(clinicId)
    {
        OrganizationId = Rules.Identifier(organizationId, "Organização");
        AppointmentId = Rules.Identifier(appointmentId, "Marcação");
        PatientId = Rules.Identifier(patientId, "Cliente");
        PortalRequestOwnerId = Rules.PlainText(portalRequestOwnerId, 450, "Titular do pedido");
    }

    public Guid OrganizationId { get; private set; }
    public Guid AppointmentId { get; private set; }
    public Guid PatientId { get; private set; }
    public string? PortalRequestOwnerId { get; private set; }
    public PreIntakeStatus Status { get; private set; } = PreIntakeStatus.Submitted;
    public string? MainReason { get; private set; }
    public string? AllergiesOrContraindications { get; private set; }
    public string? CurrentMedicationOrConditions { get; private set; }
    public string? AdditionalNotes { get; private set; }
    public DateTimeOffset? ConsentAcceptedAtUtc { get; private set; }
    public string? ConsentVersion { get; private set; }
    public DateTimeOffset? ConsentRevokedAtUtc { get; private set; }
    public DateTimeOffset? SubmittedAtUtc { get; private set; }
    public DateTimeOffset UpdatedAtUtc { get; private set; }
    public int Version { get; private set; } = 1;

    /// <summary>First submission: records the art. 9 consent and the clinical answers together.</summary>
    public void Submit(
        string? mainReason,
        string? allergiesOrContraindications,
        string? currentMedicationOrConditions,
        string? additionalNotes,
        DateTimeOffset now
    )
    {
        if (Status != PreIntakeStatus.Submitted || ConsentAcceptedAtUtc is not null)
        {
            throw new ConflictException("Esta pré-ficha já foi submetida. Utilize a edição.");
        }

        ApplyContent(
            mainReason,
            allergiesOrContraindications,
            currentMedicationOrConditions,
            additionalNotes
        );
        var utc = now.ToUniversalTime();
        ConsentAcceptedAtUtc = utc;
        ConsentVersion = ConsentVersionV1;
        ConsentRevokedAtUtc = null;
        SubmittedAtUtc = utc;
        UpdatedAtUtc = utc;
    }

    /// <summary>Edit while still submitted: the patient re-accepts consent on every save.</summary>
    public void Update(
        string? mainReason,
        string? allergiesOrContraindications,
        string? currentMedicationOrConditions,
        string? additionalNotes,
        DateTimeOffset now
    )
    {
        if (Status != PreIntakeStatus.Submitted)
        {
            throw new ConflictException("A pré-ficha já não está ativa.");
        }

        ApplyContent(
            mainReason,
            allergiesOrContraindications,
            currentMedicationOrConditions,
            additionalNotes
        );
        var utc = now.ToUniversalTime();
        ConsentAcceptedAtUtc = utc;
        ConsentVersion = ConsentVersionV1;
        ConsentRevokedAtUtc = null;
        UpdatedAtUtc = utc;
        Version++;
    }

    /// <summary>Art. 7(3) withdrawal: clears the clinical answers in place and keeps the audit row.</summary>
    public void Revoke(DateTimeOffset now)
    {
        if (Status != PreIntakeStatus.Submitted)
        {
            throw new ConflictException("A pré-ficha já não está ativa.");
        }

        ClearClinical();
        var utc = now.ToUniversalTime();
        Status = PreIntakeStatus.Revoked;
        ConsentRevokedAtUtc = utc;
        UpdatedAtUtc = utc;
        Version++;
    }

    /// <summary>GDPR erasure: clears clinical content and the portal owner link, in every workspace.</summary>
    public void Anonymize(DateTimeOffset now)
    {
        if (Status == PreIntakeStatus.Anonymized)
        {
            return;
        }

        ClearClinical();
        PortalRequestOwnerId = null;
        Status = PreIntakeStatus.Anonymized;
        UpdatedAtUtc = now.ToUniversalTime();
        Version++;
    }

    /// <summary>Retention purge of clinical content on dead appointments; consent metadata is kept.</summary>
    public void Purge(DateTimeOffset now)
    {
        if (Status != PreIntakeStatus.Submitted)
        {
            throw new ConflictException("Só é possível expurgar uma pré-ficha submetida.");
        }

        ClearClinical();
        Status = PreIntakeStatus.Purged;
        UpdatedAtUtc = now.ToUniversalTime();
        Version++;
    }

    private void ApplyContent(
        string? mainReason,
        string? allergiesOrContraindications,
        string? currentMedicationOrConditions,
        string? additionalNotes
    )
    {
        // Error messages carry the field name and limit only, never the submitted value.
        MainReason =
            Rules.PlainText(mainReason, 1000, "Motivo principal", true)
            ?? throw new DomainException("Indique o motivo principal da pré-ficha.");
        AllergiesOrContraindications = Rules.PlainText(
            allergiesOrContraindications,
            1000,
            "Alergias ou contraindicações",
            true
        );
        CurrentMedicationOrConditions = Rules.PlainText(
            currentMedicationOrConditions,
            1000,
            "Medicação ou estados atuais",
            true
        );
        AdditionalNotes = Rules.PlainText(additionalNotes, 1500, "Notas adicionais", true);
    }

    private void ClearClinical()
    {
        MainReason = null;
        AllergiesOrContraindications = null;
        CurrentMedicationOrConditions = null;
        AdditionalNotes = null;
    }
}
