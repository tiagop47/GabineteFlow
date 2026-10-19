using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class PatientPrivacyRepository(ApplicationDbContext db, TimeProvider clock)
    : IPatientPrivacyRepository
{
    public async Task<PatientCommunicationPreferences> GetCommunicationPreferencesAsync(Guid organizationId, Guid patientId, CancellationToken ct)
    {
        var patient = await db.Patients.AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == organizationId && x.Id == patientId, ct)
            ?? throw new NotFoundException();
        return Preferences(patient);
    }

    public async Task<PatientCommunicationPreferences> UpdateCommunicationPreferencesAsync(ClinicContext context, Guid organizationId, Guid patientId, UpdatePatientCommunicationPreferences request, CancellationToken ct)
    {
        var patient = await db.Patients.SingleOrDefaultAsync(x => x.OrganizationId == organizationId && x.Id == patientId, ct)
            ?? throw new NotFoundException();
        if (patient.Version != request.Version)
            throw new StaleVersionException();
        var at = clock.GetUtcNow();
        var changes = new[]
        {
            ("TransactionalSmsAllowed", patient.TransactionalSmsAllowed, request.TransactionalSmsAllowed),
            ("TransactionalEmailAllowed", patient.TransactionalEmailAllowed, request.TransactionalEmailAllowed),
            ("PromotionalSmsConsent", patient.PromotionalSmsConsent, request.PromotionalSmsConsent),
            ("PromotionalEmailConsent", patient.PromotionalEmailConsent, request.PromotionalEmailConsent),
        };
        patient.UpdateCommunicationPreferences(request.TransactionalSmsAllowed, request.TransactionalEmailAllowed, request.PromotionalSmsConsent, request.PromotionalEmailConsent, at, context.ActorId);
        db.AuditEntries.Add(new(context.ClinicId, context.ActorId, "Patient.CommunicationPreferencesUpdated", patientId, at));
        foreach (var (name, before, after) in changes.Where(change => change.Item2 != change.Item3))
            db.AuditEntries.Add(new(context.ClinicId, context.ActorId, $"Patient.{name}.{(after ? "Granted" : "Revoked")}", patientId, at));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new StaleVersionException(); }
        return Preferences(patient);
    }

    private static PatientCommunicationPreferences Preferences(Patient patient) => new(
        patient.TransactionalSmsAllowed, patient.TransactionalEmailAllowed,
        patient.PromotionalSmsConsent, patient.PromotionalEmailConsent,
        patient.CommunicationPreferencesUpdatedAt, patient.CommunicationPreferencesUpdatedBy, patient.Version);

    public async Task AuditAsync(ClinicContext context, string action, Guid resource, CancellationToken ct)
    {
        db.AuditEntries.Add(new(context.ClinicId, context.ActorId, action, resource, clock.GetUtcNow()));
        await db.SaveChangesAsync(ct);
    }

    public Task<bool> PractitionerTreatsPatientAsync(
        Guid clinicId,
        Guid practitionerId,
        Guid patientId,
        CancellationToken ct
    ) =>
        db.Appointments.AnyAsync(
            x =>
                x.ClinicId == clinicId
                && x.PractitionerId == practitionerId
                && x.PatientId == patientId
                && x.Status != AppointmentStatus.Cancelled,
            ct
        );

    public Task<bool> HasUpcomingAppointmentsAsync(
        Guid organizationId,
        Guid patientId,
        DateTimeOffset now,
        CancellationToken ct
    ) =>
        db.Appointments.AnyAsync(
            x =>
                x.OrganizationId == organizationId
                && x.PatientId == patientId
                && x.EndsAt > now
                && (x.Status == AppointmentStatus.Scheduled || x.Status == AppointmentStatus.Confirmed),
            ct
        );

    public async Task<int> AnonymizeAsync(
        ClinicContext context,
        Guid organizationId,
        Guid patientId,
        int version,
        CancellationToken ct
    )
    {
        var patient =
            await db.Patients.SingleOrDefaultAsync(
                x => x.OrganizationId == organizationId && x.Id == patientId,
                ct
            ) ?? throw new NotFoundException();
        if (patient.Version != version)
            throw new StaleVersionException();
        patient.Anonymize(PatientPrivacyService.AnonymizedName, clock.GetUtcNow(), context.ActorId);
        db.AuditEntries.Add(
            new(context.ClinicId, context.ActorId, "Patient.Anonymized", patientId, clock.GetUtcNow())
        );
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }
        return patient.Version;
    }
}
