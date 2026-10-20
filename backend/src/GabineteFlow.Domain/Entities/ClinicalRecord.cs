using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Domain.Entities;

public sealed class ClinicalRecord : ClinicEntity
{
    private ClinicalRecord() { }

    private ClinicalRecord(Guid clinicId)
        : base(clinicId) { }

    public int Version { get; private set; } = 1;

    public Guid PatientId { get; private set; }
    public Guid? AppointmentId { get; private set; }
    public Guid PractitionerId { get; private set; }
    public string PractitionerName { get; private set; } = "";
    public ClinicalRecordType Type { get; private set; }
    public string Title { get; private set; } = "";
    public string Notes { get; private set; } = "";
    public string? Diagnosis { get; private set; }
    public string? Prescription { get; private set; }
    public bool IsConfidential { get; private set; }
    public DateTimeOffset RecordedAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? UpdatedAt { get; private set; }
    public string CreatedBy { get; private set; } = "";

    public static ClinicalRecord Create(
        Guid clinicId,
        Guid patientId,
        Guid practitionerId,
        string practitionerName,
        ClinicalRecordType type,
        string title,
        string notes,
        string? diagnosis,
        string? prescription,
        bool isConfidential,
        DateTimeOffset recordedAt,
        DateTimeOffset createdAt,
        string createdBy,
        Guid? appointmentId = null
    )
    {
        Rules.Identifier(clinicId, "Gabinete");
        Rules.Identifier(patientId, "Paciente");
        Rules.Identifier(practitionerId, "Profissional");
        var pName = Rules.Text(practitionerName, 100, "Nome do profissional");
        var cleanTitle = Rules.Text(title, 150, "Título");
        var cleanNotes = Rules.Text(notes, 4000, "Notas clínicas");
        var cleanDiag = Rules.Optional(diagnosis, 250, "Diagnóstico");
        var cleanPresc = Rules.Optional(prescription, 1000, "Prescrição / Recomendações");
        var cleanUser = Rules.Text(createdBy, 100, "Autor");

        return new ClinicalRecord(clinicId)
        {
            PatientId = patientId,
            AppointmentId = appointmentId,
            PractitionerId = practitionerId,
            PractitionerName = pName,
            Type = type,
            Title = cleanTitle,
            Notes = cleanNotes,
            Diagnosis = cleanDiag,
            Prescription = cleanPresc,
            IsConfidential = isConfidential,
            RecordedAt = recordedAt.ToUniversalTime(),
            CreatedAt = createdAt.ToUniversalTime(),
            CreatedBy = cleanUser,
        };
    }

    public void Update(
        ClinicalRecordType type,
        string title,
        string notes,
        string? diagnosis,
        string? prescription,
        bool isConfidential,
        DateTimeOffset now
    )
    {
        Type = type;
        Title = Rules.Text(title, 150, "Título");
        Notes = Rules.Text(notes, 4000, "Notas clínicas");
        Diagnosis = Rules.Optional(diagnosis, 250, "Diagnóstico");
        Prescription = Rules.Optional(prescription, 1000, "Prescrição / Recomendações");
        IsConfidential = isConfidential;
        UpdatedAt = now.ToUniversalTime();
        Version++;
    }
}
