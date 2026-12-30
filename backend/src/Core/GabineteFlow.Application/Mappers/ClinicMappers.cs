using System.Linq.Expressions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Security;

namespace GabineteFlow.Application.Mappers;

public static class ClinicMappers
{
    // Used inside Select: list reads ask the database for what the API returns and load no entities.
    public static readonly Expression<Func<Patient, PatientView>> AsPatientView = x => new PatientView(
        x.Id,
        x.OrganizationId,
        x.Name,
        x.Email,
        x.Phone,
        x.TaxNumber,
        x.Active,
        x.CreatedAt,
        x.Version,
        x.IsAnonymized,
        x.BirthDate,
        false,
        null,
        !x.Active && !x.IsAnonymized && x.ArchivedUtc != null
    );

    public static readonly Expression<Func<Service, ServiceView>> AsServiceView = x => new ServiceView(
        x.Id,
        x.ClinicId,
        x.Name,
        x.DurationMinutes,
        x.Price,
        x.Active,
        x.TypeId,
        x.Version,
        x.EquipmentId,
        x.Description,
        x.OccupiesPractitioner
    );

    public static readonly Expression<Func<Practitioner, PractitionerView>> AsPractitionerView =
        x => new PractitionerView(x.Id, x.ClinicId, x.Name, x.Active, x.TypeId, x.Version);

    public static readonly Expression<Func<ClinicalRecord, ClinicalRecordView>> AsClinicalRecordView =
        x => new ClinicalRecordView(
            x.Id,
            x.PatientId,
            x.AppointmentId,
            x.PractitionerId,
            x.PractitionerName,
            x.Type,
            x.Title,
            x.Notes,
            x.Diagnosis,
            x.Prescription,
            x.IsConfidential,
            x.RecordedAt,
            x.CreatedAt,
            x.UpdatedAt,
            x.Version
        );

    public static Patient ToEntity(
        this CreatePatient dto,
        Guid organization,
        DateTimeOffset now,
        DateOnly? today = null
    )
    {
        return new Patient(
            organization,
            dto.Name,
            now,
            dto.Email,
            dto.Phone,
            dto.TaxNumber,
            dto.BirthDate,
            today
        );
    }

    public static Service ToEntity(this CreateService dto, Guid clinic)
    {
        return new Service(
            clinic,
            dto.Name,
            dto.DurationMinutes,
            dto.Price,
            dto.TypeId,
            dto.EquipmentId,
            dto.Description,
            dto.OccupiesPractitioner
        );
    }

    public static Practitioner ToEntity(this CreatePractitioner dto, Guid clinic)
    {
        return new Practitioner(clinic, dto.Name, dto.TypeId);
    }

    public static PatientView ToDto(this Patient entity)
    {
        return new PatientView(
            entity.Id,
            entity.OrganizationId,
            entity.Name,
            entity.Email,
            entity.Phone,
            entity.TaxNumber,
            entity.Active,
            entity.CreatedAt,
            entity.Version,
            entity.IsAnonymized,
            entity.BirthDate,
            false,
            null,
            entity.IsArchived
        );
    }

    public static ServiceView ToDto(this Service entity)
    {
        return new ServiceView(
            entity.Id,
            entity.ClinicId,
            entity.Name,
            entity.DurationMinutes,
            entity.Price,
            entity.Active,
            entity.TypeId,
            entity.Version,
            entity.EquipmentId,
            entity.Description,
            entity.OccupiesPractitioner
        );
    }

    public static PractitionerView ToDto(this Practitioner entity)
    {
        return new PractitionerView(
            entity.Id,
            entity.ClinicId,
            entity.Name,
            entity.Active,
            entity.TypeId,
            entity.Version
        );
    }

    public static WorkspaceView ToDto(this Clinic entity)
    {
        return new WorkspaceView(entity.Id, entity.Name, entity.TimeZone, entity.TicketWidthMm);
    }

    public static AppointmentView ToDto(
        this Appointment entity,
        string patientName,
        string practitionerName,
        AppointmentConfirmationOptions? confirmation = null,
        DateTimeOffset now = default
    )
    {
        return new AppointmentView(
            entity.Id,
            entity.PatientId,
            patientName,
            entity.ServiceId,
            entity.ServiceName,
            entity.PractitionerId,
            practitionerName,
            entity.StartsAt,
            entity.EndsAt,
            entity.ExpectedPrice,
            entity.Status,
            entity.Version,
            entity.AdministrativeNotes,
            entity.Attendance,
            entity.Origin,
            entity.PendingApproval,
            entity.ClinicalAccessAuthorized,
            entity.PaymentRecorded,
            RescheduleRequestedAt: entity.RescheduleRequestedAtUtc,
            RescheduleRequestNote: entity.RescheduleRequestNote,
            ConfirmationToken: now == default ? null : confirmation?.TokenFor(entity, now)
        );
    }

    public static ClinicalRecordView ToDto(this ClinicalRecord entity)
    {
        return new ClinicalRecordView(
            entity.Id,
            entity.PatientId,
            entity.AppointmentId,
            entity.PractitionerId,
            entity.PractitionerName,
            entity.Type,
            entity.Title,
            entity.Notes,
            entity.Diagnosis,
            entity.Prescription,
            entity.IsConfidential,
            entity.RecordedAt,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.Version
        );
    }
}
