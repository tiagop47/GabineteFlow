using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

internal sealed class OnlineBookingPreIntakeStore(ApplicationDbContext db, TimeProvider? clock)
{
    private DateTimeOffset FreshNow(DateTimeOffset initial)
    {
        return OnlineBookingRepository.FreshNow(clock, initial);
    }

    private Task RequireActiveEstablishmentAsync(Guid clinic, CancellationToken ct)
    {
        return OnlineBookingRepository.RequireActiveEstablishmentAsync(db, clinic, ct);
    }

    private Task<PortalPreIntakeStub?> PortalPreIntakeStubAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        CancellationToken ct
    )
    {
        return db
            .Appointments.AsNoTracking()
            .Where(a =>
                a.ClinicId == target.ClinicId
                && a.OrganizationId == target.OrganizationId
                && a.Id == appointmentId
                && a.Origin == "Online"
                && a.PortalRequestOwnerId == ownerId
            )
            .Select(a => new PortalPreIntakeStub(
                a.PatientId,
                a.Patient.IsAnonymized,
                a.Patient.Active,
                a.PendingApproval,
                a.Status,
                a.StartsAt
            ))
            .SingleOrDefaultAsync(ct);
    }

    private static PortalPreIntakeView ToPortalView(
        AppointmentPreIntake preIntake,
        PortalPreIntakeStub appointment,
        bool preIntakeEnabled,
        DateTimeOffset now
    )
    {
        return new PortalPreIntakeView(
            preIntake.AppointmentId,
            preIntake.Status.ToString(),
            preIntake.MainReason,
            preIntake.AllergiesOrContraindications,
            preIntake.CurrentMedicationOrConditions,
            preIntake.AdditionalNotes,
            preIntake.ConsentAcceptedAtUtc,
            preIntake.ConsentVersion,
            preIntake.ConsentRevokedAtUtc,
            preIntake.UpdatedAtUtc,
            preIntake.Version,
            preIntake.Status == PreIntakeStatus.Submitted
                && preIntakeEnabled
                && !appointment.PendingApproval
                && appointment.Status is AppointmentStatus.Scheduled or AppointmentStatus.Confirmed
                && appointment.StartsAt > now
                && appointment.PatientActive,
            preIntake.Status == PreIntakeStatus.Submitted
        );
    }

    private async Task<bool> PreIntakeEnabledAsync(Guid clinicId, CancellationToken ct)
    {
        return await db
            .OnlineBookingSettings.AsNoTracking()
            .Where(s => s.ClinicId == clinicId)
            .Select(s => s.PreIntakeEnabled)
            .SingleOrDefaultAsync(ct);
    }

    public async Task<PortalPreIntakeView?> GetPortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var appointment = await PortalPreIntakeStubAsync(target, ownerId, appointmentId, ct);
        if (appointment is null || appointment.PatientAnonymized)
        {
            throw new NotFoundException();
        }

        var preIntake = await db
            .AppointmentPreIntakes.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == target.ClinicId && x.AppointmentId == appointmentId, ct);
        if (preIntake is null)
        {
            return null;
        }

        return ToPortalView(preIntake, appointment, await PreIntakeEnabledAsync(target.ClinicId, ct), now);
    }

    public async Task<PortalPreIntakeView> SavePortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        SavePortalPreIntakeRequest request,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        if (!request.ConsentAccepted)
        {
            throw new DomainException("Aceite o tratamento dos dados de saúde para enviar a pré-ficha.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await RequireActiveEstablishmentAsync(target.ClinicId, ct);
        var stub = await PortalPreIntakeStubAsync(target, ownerId, appointmentId, ct);
        if (stub is null || stub.PatientAnonymized)
        {
            throw new NotFoundException();
        }

        // Global lock order: the patient lock precedes any appointment/pre-intake row read or write.
        await AvailabilityRepository.LockPatientAsync(db, target.ClinicId, stub.PatientId, ct);
        now = FreshNow(now);

        var appointment = await db.Appointments.SingleOrDefaultAsync(
            a =>
                a.ClinicId == target.ClinicId
                && a.OrganizationId == target.OrganizationId
                && a.Id == appointmentId
                && a.Origin == "Online",
            ct
        );
        if (appointment is null || appointment.PortalRequestOwnerId != ownerId)
        {
            throw new NotFoundException();
        }

        var patient = await db.Patients.SingleOrDefaultAsync(
            p => p.OrganizationId == target.OrganizationId && p.Id == appointment.PatientId,
            ct
        );
        if (patient is null || patient.IsAnonymized)
        {
            throw new NotFoundException();
        }

        var settings = await db
            .OnlineBookingSettings.AsNoTracking()
            .SingleOrDefaultAsync(s => s.ClinicId == target.ClinicId, ct);
        if (
            settings?.PreIntakeEnabled != true
            || appointment.PendingApproval
            || appointment.Status is not (AppointmentStatus.Scheduled or AppointmentStatus.Confirmed)
            || appointment.StartsAt <= now
            || !patient.Active
        )
        {
            throw new ConflictException("A pré-ficha já não pode ser alterada neste momento.");
        }

        var preIntake = await db.AppointmentPreIntakes.SingleOrDefaultAsync(
            x => x.ClinicId == target.ClinicId && x.AppointmentId == appointmentId,
            ct
        );
        var isNew = preIntake is null;
        if (preIntake is not null && preIntake.Version != request.Version)
        {
            throw new StaleVersionException();
        }

        if (preIntake is null)
        {
            preIntake = new AppointmentPreIntake(
                target.ClinicId,
                target.OrganizationId,
                appointmentId,
                appointment.PatientId,
                ownerId
            );
            db.AppointmentPreIntakes.Add(preIntake);
            preIntake.Submit(
                request.MainReason,
                request.AllergiesOrContraindications,
                request.CurrentMedicationOrConditions,
                request.AdditionalNotes,
                now
            );
        }
        else
        {
            preIntake.Update(
                request.MainReason,
                request.AllergiesOrContraindications,
                request.CurrentMedicationOrConditions,
                request.AdditionalNotes,
                now
            );
        }

        // Audit carries identifiers only: clinical content never reaches the audit trail.
        db.AuditEntries.Add(
            new AuditEntry(
                target.ClinicId,
                ownerId,
                isNew ? "PreIntake.Submitted" : "PreIntake.Updated",
                preIntake.Id,
                now
            )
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
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new ConflictException("Já existe uma pré-ficha para esta marcação.");
        }

        var view = ToPortalView(
            preIntake,
            new PortalPreIntakeStub(
                appointment.PatientId,
                false,
                patient.Active,
                appointment.PendingApproval,
                appointment.Status,
                appointment.StartsAt
            ),
            settings.PreIntakeEnabled,
            now
        );
        return view;
    }

    public async Task<PortalPreIntakeView> RevokePortalPreIntakeAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int? version,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var stub = await PortalPreIntakeStubAsync(target, ownerId, appointmentId, ct);
        if (stub is null || stub.PatientAnonymized)
        {
            throw new NotFoundException();
        }

        await AvailabilityRepository.LockPatientAsync(db, target.ClinicId, stub.PatientId, ct);
        now = FreshNow(now);

        var appointment = await db.Appointments.SingleOrDefaultAsync(
            a =>
                a.ClinicId == target.ClinicId
                && a.OrganizationId == target.OrganizationId
                && a.Id == appointmentId
                && a.Origin == "Online",
            ct
        );
        if (appointment is null || appointment.PortalRequestOwnerId != ownerId)
        {
            throw new NotFoundException();
        }

        var patient = await db.Patients.SingleOrDefaultAsync(
            p => p.OrganizationId == target.OrganizationId && p.Id == appointment.PatientId,
            ct
        );
        if (patient is null || patient.IsAnonymized)
        {
            throw new NotFoundException();
        }

        var preIntake = await db.AppointmentPreIntakes.SingleOrDefaultAsync(
            x => x.ClinicId == target.ClinicId && x.AppointmentId == appointmentId,
            ct
        );
        if (preIntake is null || preIntake.Status != PreIntakeStatus.Submitted)
        {
            throw new ConflictException("Não existe uma pré-ficha ativa para revogar.");
        }

        if (version.HasValue && preIntake.Version != version.Value)
        {
            throw new StaleVersionException();
        }

        preIntake.Revoke(now);
        db.AuditEntries.Add(new AuditEntry(target.ClinicId, ownerId, "PreIntake.Revoked", preIntake.Id, now));
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }

        return ToPortalView(
            preIntake,
            new PortalPreIntakeStub(
                appointment.PatientId,
                false,
                patient.Active,
                appointment.PendingApproval,
                appointment.Status,
                appointment.StartsAt
            ),
            await PreIntakeEnabledAsync(target.ClinicId, ct),
            now
        );
    }

    // Pre-intake (RGPD art. 9): the patient owns the row through PortalRequestOwnerId; every read and write
    // re-verifies clinic, organization, owner and patient anonymization, and mutations run under the patient lock.

    private sealed record PortalPreIntakeStub(
        Guid PatientId,
        bool PatientAnonymized,
        bool PatientActive,
        bool PendingApproval,
        AppointmentStatus Status,
        DateTimeOffset StartsAt
    );
}
