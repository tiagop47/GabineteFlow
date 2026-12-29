using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Mappers;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;

namespace GabineteFlow.Application.Services;

public sealed class ClinicalRecordsApplicationService(
    IClinicalRecordsRepository records,
    IAppointmentRepository appointments,
    IPatientRepository patients,
    TimeProvider clock
)
{
    public ClinicalRecordsApplicationService(IClinicRepository store, TimeProvider clock)
        : this(store, store, store, clock) { }

    public Task<AppointmentView> AuthorizeClinicalAccessAsync(
        ClinicContext context,
        Guid id,
        int version,
        CancellationToken ct
    )
    {
        return appointments.UpdateAppointmentAsync(
            context,
            id,
            version,
            appointment => appointment.AuthorizeClinicalAccess(),
            "Appointment.ClinicalAccessAuthorized",
            ct
        );
    }

    public async Task<ClinicalRecordView> AddClinicalRecordAsync(
        ClinicContext context,
        Guid patientId,
        CreateClinicalRecord request,
        CancellationToken ct,
        string? idempotencyKey = null
    )
    {
        if (idempotencyKey is null)
        {
            var created = await BuildClinicalRecordAsync(context, patientId, request, ct);
            return (await records.AddClinicalRecordAsync(created, context.ActorId, ct)).ToDto();
        }

        var key = Rules.Text(idempotencyKey, 100, "Idempotency-Key");
        var keyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        var normalizedRequest = new
        {
            patientId,
            request.AppointmentId,
            request.PractitionerId,
            request.Type,
            Title = Rules.Text(request.Title, 150, "Título"),
            Notes = Rules.Text(request.Notes, 4000, "Notas clínicas"),
            Diagnosis = Rules.Optional(request.Diagnosis, 250, "Diagnóstico"),
            Prescription = Rules.Optional(request.Prescription, 1000, "Prescrição / Recomendações"),
            request.IsConfidential,
            RecordedAt = request.RecordedAt?.ToUniversalTime(),
        };
        var requestHash = Convert.ToHexString(
            SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(normalizedRequest))
        );
        var record = await records.AddIdempotentClinicalRecordAsync(
            context,
            keyHash,
            requestHash,
            () => BuildClinicalRecordAsync(context, patientId, request, ct),
            ct
        );
        return record.ToDto();
    }

    private async Task<ClinicalRecord> BuildClinicalRecordAsync(
        ClinicContext context,
        Guid patientId,
        CreateClinicalRecord request,
        CancellationToken ct
    )
    {
        Rules.Identifier(patientId, "Paciente");
        Rules.Identifier(request.PractitionerId, "Profissional");

        var patient =
            await appointments.GetPatientAsync(context.ClinicId, patientId, ct)
            ?? throw new NotFoundException();
        if (!patient.Active)
        {
            throw new DomainException("O paciente encontra-se inativo.");
        }

        var practitioner =
            await appointments.GetPractitionerAsync(context.ClinicId, request.PractitionerId, ct)
            ?? throw new NotFoundException();
        if (!practitioner.Active)
        {
            throw new DomainException("O profissional selecionado encontra-se inativo.");
        }

        if (request.AppointmentId.HasValue)
        {
            var apt =
                await appointments.GetAppointmentAsync(context.ClinicId, request.AppointmentId.Value, ct)
                ?? throw new NotFoundException();
            if (apt.PatientId != patientId)
            {
                throw new DomainException("A consulta indicada não pertence a este paciente.");
            }
        }

        var now = clock.GetUtcNow();
        return ClinicalRecord.Create(
            context.ClinicId,
            patientId,
            practitioner.Id,
            practitioner.Name,
            request.Type,
            request.Title,
            request.Notes,
            request.Diagnosis,
            request.Prescription,
            request.IsConfidential,
            request.RecordedAt ?? now,
            now,
            context.ActorId,
            request.AppointmentId
        );
    }

    public async Task<ClinicalRecordView> UpdateClinicalRecordAsync(
        ClinicContext context,
        Guid patientId,
        Guid recordId,
        UpdateClinicalRecord request,
        CancellationToken ct
    )
    {
        Rules.Identifier(patientId, "Paciente");
        Rules.Identifier(recordId, "Registo Clínico");

        var record =
            await records.GetClinicalRecordAsync(context.ClinicId, recordId, ct)
            ?? throw new NotFoundException();
        if (record.PatientId != patientId)
        {
            throw new DomainException("A nota clínica não pertence ao paciente indicado.");
        }

        if (request.Version < 1 || record.Version != request.Version)
        {
            throw new StaleVersionException();
        }

        var now = clock.GetUtcNow();
        record.Update(
            request.Type,
            request.Title,
            request.Notes,
            request.Diagnosis,
            request.Prescription,
            request.IsConfidential,
            now
        );

        await records.UpdateClinicalRecordAsync(record, context.ActorId, ct);
        return record.ToDto();
    }

    public async Task<IReadOnlyList<ClinicalRecordView>> GetPatientClinicalTimelineAsync(
        ClinicContext context,
        Guid patientId,
        CancellationToken ct
    )
    {
        Rules.Identifier(patientId, "Paciente");
        var patient =
            await appointments.GetPatientAsync(context.ClinicId, patientId, ct)
            ?? throw new NotFoundException();

        return await records.ListClinicalRecordsByPatientAsync(context.ClinicId, patientId, true, ct);
    }

    public async Task<IReadOnlyList<PatientPreIntakeExport>> ListPatientPreIntakesAsync(
        Guid clinic,
        Guid patientId,
        CancellationToken ct
    )
    {
        Rules.Identifier(patientId, "Paciente");
        if (await appointments.GetPatientAsync(clinic, patientId, ct) is null)
        {
            throw new NotFoundException();
        }

        return await records.ListPatientPreIntakesAsync(clinic, patientId, ct);
    }

    public Task<IReadOnlyList<Guid>> AuthorizedHistoryClinicsAsync(
        Guid clinic,
        CancellationToken ct,
        bool clinical = false
    )
    {
        return patients.AuthorizedHistoryClinicsAsync(clinic, ct, clinical);
    }
}
