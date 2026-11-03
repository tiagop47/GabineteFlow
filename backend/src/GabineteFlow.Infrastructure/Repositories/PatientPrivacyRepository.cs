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
                && x.ClinicalAccessAuthorized
                && !x.PendingApproval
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
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var patient =
            await db.Patients.SingleOrDefaultAsync(
                x => x.OrganizationId == organizationId && x.Id == patientId,
                ct
            ) ?? throw new NotFoundException();
        if (patient.Version != version)
            throw new StaleVersionException();
        patient.Anonymize(PatientPrivacyService.AnonymizedName);
        // The XD keeps this person's data: remember which customers not to import again, unlinked from the patient.
        var customers = await db
            .CustomerReferences.Where(x =>
                x.PatientId == patientId && EF.Property<Guid>(x, "OrganizationId") == organizationId
            )
            .Select(x => new { x.ConnectionId, x.CustomerId })
            .Distinct()
            .ToListAsync(ct);
        var customerIds = customers.Select(x => x.CustomerId).ToArray();
        var alreadyErased = await db
            .ErasedXdCustomers.Where(x =>
                x.OrganizationId == organizationId && customerIds.Contains(x.CustomerId)
            )
            .Select(x => new { x.ConnectionId, x.CustomerId })
            .ToListAsync(ct);
        db.ErasedXdCustomers.AddRange(
            customers
                .Except(alreadyErased)
                .Select(x => new ErasedXdCustomer(
                    organizationId,
                    x.ConnectionId,
                    x.CustomerId,
                    clock.GetUtcNow()
                ))
        );
        // Explicit erasure exception to immutable history: remove the identifying XD mapping in every
        // workspace of this organization, while preserving appointments, clinical records and audit.
        await db
            .CustomerReferences.Where(x =>
                x.PatientId == patientId && EF.Property<Guid>(x, "OrganizationId") == organizationId
            )
            .ExecuteDeleteAsync(ct);
        db.AuditEntries.Add(
            new(context.ClinicId, context.ActorId, "Patient.Anonymized", patientId, clock.GetUtcNow())
        );
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }
        return patient.Version;
    }
}
