using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Mappers;

public static class ClinicMappers
{
    public static Patient ToEntity(this CreatePatient dto, Guid organization, DateTimeOffset now) =>
        new(organization, dto.Name, now, dto.Email, dto.Phone, dto.TaxNumber, dto.BirthDate);

    public static Service ToEntity(this CreateService dto, Guid clinic) =>
        new(clinic, dto.Name, dto.DurationMinutes, dto.Price, dto.TypeId);

    public static Practitioner ToEntity(this CreatePractitioner dto, Guid clinic) =>
        new(clinic, dto.Name, dto.TypeId);

    public static PatientView ToDto(this Patient entity) =>
        new(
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
            entity.BirthDate
        );

    public static ServiceView ToDto(this Service entity) =>
        new(
            entity.Id,
            entity.ClinicId,
            entity.Name,
            entity.DurationMinutes,
            entity.Price,
            entity.Active,
            entity.TypeId,
            entity.Version
        );

    public static PractitionerView ToDto(this Practitioner entity) =>
        new(entity.Id, entity.ClinicId, entity.Name, entity.Active, entity.TypeId, entity.Version);

    public static WorkspaceView ToDto(this Clinic entity) =>
        new(entity.Id, entity.Name, entity.TimeZone, entity.TicketWidthMm);

    public static AppointmentView ToDto(
        this Appointment entity,
        string patientName,
        string practitionerName
    ) =>
        new(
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
            entity.PaymentRecorded
        );

    public static ClinicalRecordView ToDto(this ClinicalRecord entity) =>
        new(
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
