using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Tests;

public sealed class PatientArchiveTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Manual_archive_is_reversible_and_idempotent()
    {
        var patient = new Patient(Guid.NewGuid(), "Paciente de teste", Now, "teste@example.invalid");
        Assert.True(patient.Archive(Now));
        Assert.False(patient.Active);
        Assert.True(patient.IsArchived);
        Assert.Equal(Now, patient.ArchivedUtc);
        Assert.False(patient.Archive(Now.AddMinutes(1)));
        Assert.Equal(Now, patient.ArchivedUtc);
        Assert.Equal(2, patient.Version);

        Assert.True(patient.Reactivate());
        Assert.True(patient.Active);
        Assert.False(patient.IsArchived);
        Assert.Null(patient.ArchivedUtc);
        Assert.False(patient.Reactivate());
        Assert.Equal(3, patient.Version);
        Assert.Equal("teste@example.invalid", patient.Email);
    }

    [Fact]
    public void Legacy_deactivation_and_anonymization_do_not_allow_reactivation()
    {
        var legacy = new Patient(Guid.NewGuid(), "Duplicado de teste", Now);
        legacy.Deactivate();
        Assert.False(legacy.IsArchived);
        Assert.Throws<ConflictException>(() => legacy.Reactivate());
        Assert.Throws<ConflictException>(() => legacy.Archive(Now));

        var anonymized = new Patient(Guid.NewGuid(), "Paciente de teste", Now);
        anonymized.Archive(Now);
        anonymized.Anonymize("Paciente anonimizado");
        Assert.True(anonymized.IsAnonymized);
        Assert.False(anonymized.IsArchived);
        Assert.Null(anonymized.ArchivedUtc);
        Assert.Throws<ConflictException>(() => anonymized.Reactivate());
    }

    [Fact]
    public void New_appointments_require_reactivating_the_archived_patient()
    {
        var clinic = Guid.NewGuid();
        var patient = new Patient(clinic, "Paciente de teste", Now);
        var service = new Service(clinic, "Consulta", 30, 25);
        var practitioner = new Practitioner(clinic, "Profissional de teste");
        var start = Now.AddDays(1);

        Appointment Schedule()
        {
            return Appointment.Schedule(clinic, patient, service, practitioner, start, null, null, null);
        }

        var existing = Schedule();
        patient.Archive(Now);
        Assert.Throws<ConflictException>(() => Schedule());
        Assert.Equal(start, existing.StartsAt);
        Assert.Equal(patient.Id, existing.PatientId);

        patient.Reactivate();
        Assert.Equal(patient.Id, Schedule().PatientId);
    }
}
