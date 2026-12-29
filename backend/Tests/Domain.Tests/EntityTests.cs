using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Tests;

public sealed class EntityTests
{
    [Fact]
    public void Anonymization_is_explicit_and_cannot_be_undone_by_editing_the_patient()
    {
        var patient = new Patient(
            Guid.NewGuid(),
            "Ana",
            DateTimeOffset.UtcNow,
            "ana@example.invalid",
            "912345678",
            "123456789"
        );
        patient.Anonymize("Paciente anonimizado");
        Assert.True(patient.IsAnonymized);
        Assert.False(patient.Active);
        Assert.Null(patient.Email);
        Assert.Null(patient.Phone);
        Assert.Null(patient.TaxNumber);
        Assert.Throws<DomainException>(() => patient.Update("Ana", null, null, null));
    }

    private readonly Guid clinic = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 10, 4, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Patient_normalizes_contact_information_and_can_be_deactivated()
    {
        var patient = new Patient(clinic, " Ana ", Now, " ana@example.com ", " 123 ", " ");
        Assert.Equal("Ana", patient.Name);
        Assert.Equal("ana@example.com", patient.Email);
        Assert.Equal("123", patient.Phone);
        Assert.Null(patient.TaxNumber);
        Assert.Equal(Now, patient.CreatedAt);
        Assert.NotEqual(Guid.Empty, patient.Id);
        patient.Deactivate();
        Assert.False(patient.Active);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(null)]
    public void Named_entities_reject_empty_names(string? name)
    {
        Assert.Throws<DomainException>(() => new Patient(clinic, name!, Now));
        Assert.Throws<DomainException>(() => new Service(clinic, name!, 30, 10));
        Assert.Throws<DomainException>(() => new Practitioner(clinic, name!));
        Assert.Throws<DomainException>(() => new Clinic(clinic, name!));
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("a@localhost")]
    [InlineData("Name <a@example.com>")]
    public void Patient_rejects_invalid_email(string email)
    {
        Assert.Throws<DomainException>(() => new Patient(clinic, "Ana", Now, email));
    }

    [Fact]
    public void Patient_rejects_oversized_fields()
    {
        Assert.Throws<DomainException>(() => new Patient(clinic, new string('a', 101), Now));
        Assert.Throws<DomainException>(() => new Patient(clinic, "Ana", Now, phone: new string('1', 31)));
        Assert.Throws<DomainException>(() => new Patient(clinic, "Ana", Now, taxNumber: new string('1', 31)));
    }

    [Fact]
    public void Entities_reject_empty_clinic_identifiers()
    {
        Assert.Throws<DomainException>(() => new Patient(Guid.Empty, "Ana", Now));
        Assert.Throws<DomainException>(() => new Service(Guid.Empty, "Consulta", 30, 10));
        Assert.Throws<DomainException>(() => new Practitioner(Guid.Empty, "Profissional"));
        Assert.Throws<DomainException>(() => new Clinic(Guid.Empty, "Gabinete"));
    }

    [Theory]
    [InlineData(5, 0)]
    [InlineData(480, 999999.99)]
    public void Service_accepts_boundary_values(int minutes, double price)
    {
        var service = new Service(clinic, " Consulta ", minutes, (decimal)price);
        Assert.Equal("Consulta", service.Name);
        Assert.Equal(minutes, service.DurationMinutes);
        Assert.Equal((decimal)price, service.Price);
        service.Deactivate();
        Assert.False(service.Active);
    }

    [Theory]
    [InlineData(4, 10)]
    [InlineData(481, 10)]
    [InlineData(30, -1)]
    [InlineData(30, 1000000)]
    [InlineData(30, 1.001)]
    public void Service_rejects_invalid_duration_or_price(int minutes, double price)
    {
        Assert.Throws<DomainException>(() => new Service(clinic, "Consulta", minutes, (decimal)price));
    }

    [Fact]
    public void Practitioner_normalizes_name_and_can_be_deactivated()
    {
        var practitioner = new Practitioner(clinic, " Maria ");
        Assert.Equal("Maria", practitioner.Name);
        practitioner.Deactivate();
        Assert.False(practitioner.Active);
    }

    [Fact]
    public void Appointment_keeps_price_snapshot_when_service_price_changes()
    {
        var patient = new Patient(clinic, "Ana", Now);
        var service = new Service(clinic, "Consulta", 30, 10);
        var practitioner = new Practitioner(clinic, "Maria");
        var appointment = Appointment.Schedule(clinic, patient, service, practitioner, Now, null, null, null);

        service.ChangePrice(25);

        Assert.Equal(10, appointment.ExpectedPrice);
        Assert.Equal(Now.AddMinutes(30), appointment.EndsAt);
        Assert.Equal(25, service.Price);
        Assert.Throws<DomainException>(() => service.ChangePrice(-1));
        Assert.Equal(25, service.Price);
    }

    [Fact]
    public void Birth_date_is_compared_against_the_clinic_day_not_utc()
    {
        // Lisboa no verão (UTC+1): 2026-07-14T23:30Z já é 2026-07-15 localmente.
        var lisbonSummer = new DateTimeOffset(2026, 7, 14, 23, 30, 0, TimeSpan.Zero);
        var lisbonToday = new DateOnly(2026, 7, 15);
        var patient = new Patient(clinic, "Ana", lisbonSummer, birthDate: lisbonToday, today: lisbonToday);
        Assert.Equal(lisbonToday, patient.BirthDate);
        patient.ChangeBirthDate(lisbonToday, lisbonToday);
        Assert.Equal(lisbonToday, patient.BirthDate);

        // Açores no inverno (UTC-1): 2026-12-29T00:30Z ainda é 2026-12-28 localmente.
        var azoresWinter = new DateTimeOffset(2026, 12, 29, 0, 30, 0, TimeSpan.Zero);
        var azoresToday = new DateOnly(2026, 12, 28);
        Assert.Throws<DomainException>(() =>
            new Patient(
                clinic,
                "Ana",
                azoresWinter,
                birthDate: new DateOnly(2026, 12, 29),
                today: azoresToday
            )
        );
        Assert.Throws<DomainException>(() =>
            patient.ChangeBirthDate(new DateOnly(2026, 12, 29), azoresToday)
        );
        Assert.Equal(lisbonToday, patient.BirthDate);
    }

    [Fact]
    public void Invalid_clinic_update_leaves_previous_state_intact()
    {
        var entity = new Clinic(clinic, "Gabinete", "UTC");
        Assert.Throws<DomainException>(() => entity.Update("Novo", "Invalid/Zone"));
        Assert.Equal("Gabinete", entity.Name);
        Assert.Equal("UTC", entity.TimeZone);
        entity.Update(" Novo ", "Atlantic/Azores");
        Assert.Equal("Novo", entity.Name);
        Assert.Equal("Atlantic/Azores", entity.TimeZone);
    }

    [Fact]
    public void External_reference_requires_complete_identity()
    {
        var patient = Guid.NewGuid();
        var connection = Guid.NewGuid();
        var reference = new ExternalCustomerReference(clinic, patient, connection, 1, "key", Now);
        Assert.Equal(patient, reference.PatientId);
        Assert.Equal(connection, reference.ConnectionId);
        Assert.Equal("key", reference.CustomerKey);
        Assert.Throws<DomainException>(() =>
            new ExternalCustomerReference(clinic, Guid.Empty, connection, 1, "key", Now)
        );
        Assert.Throws<DomainException>(() =>
            new ExternalCustomerReference(clinic, patient, Guid.Empty, 1, "key", Now)
        );
        Assert.Throws<DomainException>(() =>
            new ExternalCustomerReference(clinic, patient, connection, 0, "key", Now)
        );
        Assert.Throws<DomainException>(() =>
            new ExternalCustomerReference(clinic, patient, connection, 1, "", Now)
        );
    }

    [Fact]
    public void Audit_requires_actor_action_and_resource()
    {
        var resource = Guid.NewGuid();
        var entry = new AuditEntry(clinic, "actor", "Patient.Created", resource, Now);
        Assert.Equal(resource, entry.ResourceId);
        Assert.Equal(Now, entry.At);
        Assert.Throws<DomainException>(() => new AuditEntry(clinic, "", "action", resource, Now));
        Assert.Throws<DomainException>(() => new AuditEntry(clinic, "actor", "", resource, Now));
        Assert.Throws<DomainException>(() => new AuditEntry(clinic, "actor", "action", Guid.Empty, Now));
    }

    [Fact]
    public void Idempotency_requires_valid_request_identity()
    {
        var appointment = Guid.NewGuid();
        var hash = new string('A', 64);
        var record = new IdempotencyRecord(clinic, "actor", "key", hash, appointment);
        Assert.Equal(hash, record.RequestHash);
        Assert.Equal(appointment, record.AppointmentId);
        Assert.Throws<DomainException>(() => new IdempotencyRecord(clinic, "", "key", hash, appointment));
        Assert.Throws<DomainException>(() => new IdempotencyRecord(clinic, "actor", "", hash, appointment));
        Assert.Throws<DomainException>(() =>
            new IdempotencyRecord(clinic, "actor", "key", "invalid", appointment)
        );
        Assert.Throws<DomainException>(() => new IdempotencyRecord(clinic, "actor", "key", hash, Guid.Empty));
    }

    [Theory]
    [InlineData("patient")]
    [InlineData("service")]
    [InlineData("practitioner")]
    public void Appointment_rejects_inactive_participants(string inactive)
    {
        var patient = new Patient(clinic, "Ana", Now);
        var service = new Service(clinic, "Consulta", 30, 10);
        var practitioner = new Practitioner(clinic, "Maria");
        if (inactive == "patient")
        {
            patient.Deactivate();
        }

        if (inactive == "service")
        {
            service.Deactivate();
        }

        if (inactive == "practitioner")
        {
            practitioner.Deactivate();
        }

        Assert.Throws<DomainException>(() =>
            Appointment.Schedule(clinic, patient, service, practitioner, Now, null, null, null)
        );
    }

    [Fact]
    public void ClinicalRecord_creates_validates_and_updates_cleanly()
    {
        var patientId = Guid.NewGuid();
        var practitionerId = Guid.NewGuid();
        var record = ClinicalRecord.Create(
            clinic,
            patientId,
            practitionerId,
            "Dra. Maria",
            ClinicalRecordType.Consultation,
            "Consulta de Rotina",
            "Paciente refere dores musculares lombares há 3 dias.",
            "Lombalgia mecânica",
            "Repouso relativo e alongamentos.",
            false,
            Now,
            Now,
            "dra.maria"
        );

        Assert.Equal(clinic, record.ClinicId);
        Assert.Equal(patientId, record.PatientId);
        Assert.Equal(practitionerId, record.PractitionerId);
        Assert.Equal("Dra. Maria", record.PractitionerName);
        Assert.Equal(ClinicalRecordType.Consultation, record.Type);
        Assert.Equal("Consulta de Rotina", record.Title);
        Assert.Equal("Paciente refere dores musculares lombares há 3 dias.", record.Notes);
        Assert.Equal("Lombalgia mecânica", record.Diagnosis);
        Assert.Equal("Repouso relativo e alongamentos.", record.Prescription);
        Assert.False(record.IsConfidential);
        Assert.Equal(Now, record.RecordedAt);
        Assert.Null(record.UpdatedAt);

        var updateTime = Now.AddHours(2);
        record.Update(
            ClinicalRecordType.Evolution,
            "Evolução Positiva",
            "Paciente com melhoria significativa após tratamento.",
            "Lombalgia em resolução",
            "Manter reforço muscular.",
            true,
            updateTime
        );

        Assert.Equal(ClinicalRecordType.Evolution, record.Type);
        Assert.Equal("Evolução Positiva", record.Title);
        Assert.Equal("Paciente com melhoria significativa após tratamento.", record.Notes);
        Assert.True(record.IsConfidential);
        Assert.Equal(updateTime, record.UpdatedAt);
    }

    [Fact]
    public void ClinicalRecord_rejects_invalid_inputs()
    {
        var patientId = Guid.NewGuid();
        var practitionerId = Guid.NewGuid();

        // Empty title
        Assert.Throws<DomainException>(() =>
            ClinicalRecord.Create(
                clinic,
                patientId,
                practitionerId,
                "Dra. Maria",
                ClinicalRecordType.Consultation,
                "",
                "Notas válidas",
                null,
                null,
                false,
                Now,
                Now,
                "user"
            )
        );

        // Empty notes
        Assert.Throws<DomainException>(() =>
            ClinicalRecord.Create(
                clinic,
                patientId,
                practitionerId,
                "Dra. Maria",
                ClinicalRecordType.Consultation,
                "Título",
                "   ",
                null,
                null,
                false,
                Now,
                Now,
                "user"
            )
        );

        // Empty patient
        Assert.Throws<DomainException>(() =>
            ClinicalRecord.Create(
                clinic,
                Guid.Empty,
                practitionerId,
                "Dra. Maria",
                ClinicalRecordType.Consultation,
                "Título",
                "Notas",
                null,
                null,
                false,
                Now,
                Now,
                "user"
            )
        );
    }
}
