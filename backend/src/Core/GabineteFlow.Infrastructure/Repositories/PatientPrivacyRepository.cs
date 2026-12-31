using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class PatientPrivacyRepository(
    ApplicationDbContext db,
    TimeProvider clock,
    ICommunicationPrivacyService communications,
    IRecipientPreferencesService preferences,
    ICallerContextAccessor? caller = null
) : IPatientPrivacyRepository
{
    private readonly ClinicOrganizationScope scope = new(db, caller);

    public async Task AuditAsync(ClinicContext context, string action, Guid resource, CancellationToken ct)
    {
        db.AuditEntries.Add(new(context.ClinicId, context.ActorId, action, resource, clock.GetUtcNow()));
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<XdContactExport>> XdContactsAsync(
        IReadOnlyCollection<Guid> clinicIds,
        Guid patientId,
        CancellationToken ct
    ) => (
            await db
                .XdContactStates.AsNoTracking()
                .Where(x => clinicIds.Contains(x.ClinicId) && x.Reference.PatientId == patientId)
                .OrderBy(x => x.Reference.CustomerId)
                .ThenBy(x => x.Field)
                .Select(x => new
                {
                    x.Reference.CustomerId,
                    x.Field,
                    x.Synced,
                    x.Issue,
                    x.IssueXdValue,
                    x.WrittenValue,
                    x.PreviousXdValue,
                })
                .ToListAsync(ct)
        ).Select(x => new XdContactExport(x.CustomerId, x.Field.ToString(), x.Synced, x.Issue.ToString(), x.IssueXdValue, x.WrittenValue, x.PreviousXdValue)).ToList();

    public async Task<PreIntakeAppointmentSnapshot?> GetPreIntakeSnapshotAsync(
        Guid clinicId,
        Guid appointmentId,
        CancellationToken ct
    )
    {
        // One left join: authorization facts and the submitted answers come from a single
        // PostgreSQL snapshot, so a concurrent submit/revoke cannot split the two reads.
        var row = await db
            .Appointments.AsNoTracking()
            .Where(x =>
                x.ClinicId == clinicId
                && x.Id == appointmentId
                && (scope.SessionOrganization == null || x.OrganizationId == scope.SessionOrganization)
            )
            .GroupJoin(
                db.AppointmentPreIntakes.AsNoTracking()
                    .Where(x => x.ClinicId == clinicId && x.Status == PreIntakeStatus.Submitted),
                appointment => appointment.Id,
                intake => intake.AppointmentId,
                (appointment, intakes) => new { appointment, intakes }
            )
            .SelectMany(
                x => x.intakes.DefaultIfEmpty(),
                (x, intake) => new { appointment = x.appointment, intake }
            )
            .Select(x => new
            {
                x.appointment.PatientId,
                x.appointment.PractitionerId,
                x.appointment.Status,
                x.appointment.PendingApproval,
                x.appointment.ClinicalAccessAuthorized,
                x.intake,
            })
            .SingleOrDefaultAsync(ct);
        if (row is null)
            return null;
        var intakeRow = row.intake;
        var intake = intakeRow is null
            ? null
            : new ClinicalPreIntakeView(
                intakeRow.Id,
                intakeRow.AppointmentId,
                intakeRow.PatientId,
                intakeRow.MainReason ?? "",
                intakeRow.AllergiesOrContraindications,
                intakeRow.CurrentMedicationOrConditions,
                intakeRow.AdditionalNotes,
                intakeRow.ConsentAcceptedAtUtc ?? intakeRow.UpdatedAtUtc,
                intakeRow.ConsentVersion ?? "",
                intakeRow.SubmittedAtUtc ?? intakeRow.UpdatedAtUtc,
                intakeRow.UpdatedAtUtc
            );
        return new(
            row.PatientId,
            row.PractitionerId,
            row.Status,
            row.PendingApproval,
            row.ClinicalAccessAuthorized,
            intake
        );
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
                && (
                    x.EndsAt > now
                    || (
                        x.PendingApproval
                        && x.ProposalStatus == AppointmentProposalStatus.Proposed
                        && x.ProposalExpiresAt > now
                        && x.ProposedEndsAt > now
                    )
                )
                && (x.Status == AppointmentStatus.Scheduled || x.Status == AppointmentStatus.Confirmed),
            ct
        );

    private Task<bool> HasActiveSessionPackAsync(
        Guid organizationId,
        Guid patientId,
        DateTimeOffset now,
        CancellationToken ct
    ) =>
        db.PatientSessionPacks.AnyAsync(
            x =>
                EF.Property<Guid>(x, "OrganizationId") == organizationId
                && x.PatientId == patientId
                && x.RemainingSessions > 0
                && x.VoidedAtUtc == null
                && (x.ExpiresAtUtc == null || x.ExpiresAtUtc > now),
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
        // Global lock order (AvailabilityRepository): patient -> message-privacy -> outbox rows -> xd-erasure.
        // Matches AddAppointmentAsync's patient lock so an upcoming booking and anonymization can never both succeed.
        await AvailabilityRepository.LockPatientAsync(db, context.ClinicId, patientId, ct);
        await db.LockPatientMessagesAsync(organizationId, patientId, ct);
        var patient =
            await db.Patients.SingleOrDefaultAsync(
                x => x.OrganizationId == organizationId && x.Id == patientId,
                ct
            ) ?? throw new NotFoundException();
        if (patient.Version != version)
            throw new StaleVersionException();
        var alreadyAnonymized = patient.IsAnonymized;
        if (!alreadyAnonymized)
        {
            if (await HasUpcomingAppointmentsAsync(organizationId, patientId, clock.GetUtcNow(), ct))
                throw new ConflictException(
                    "O cliente tem marcações futuras. Cancele-as antes de anonimizar."
                );
            if (await HasActiveSessionPackAsync(organizationId, patientId, clock.GetUtcNow(), ct))
                throw new ConflictException(
                    "O cliente tem packs de sessões por utilizar. Anule as vendas ou aguarde a expiração antes de anonimizar."
                );
            patient.Anonymize(PatientPrivacyService.AnonymizedName);
        }
        // Runs inside the transaction after patient/message locks so the atomic upsert handles concurrent updates.
        await preferences.WithdrawAllAsync(organizationId, patientId, context.ActorId, ct);
        await communications.ErasePatientMessagesAsync(organizationId, patientId, ct);
        await EraseOperationalTextAsync(organizationId, patientId, ct);
        // Open tablet sessions end in every workspace. Signed proofs are kept intact with restricted access
        // until the legal retention decision (docs/ASSINATURAS.md).
        var signingClosedAt = clock.GetUtcNow();
        await db
            .SigningRequests.Where(x =>
                x.OrganizationId == organizationId
                && x.PatientId == patientId
                && x.Status == SigningRequestStatus.Pending
            )
            .ExecuteUpdateAsync(
                x =>
                    x.SetProperty(r => r.Status, SigningRequestStatus.Cancelled)
                        .SetProperty(r => r.StatusReason, "Anonymized")
                        .SetProperty(r => r.ClosedAtUtc, signingClosedAt)
                        .SetProperty(r => r.ClosedByUserId, context.ActorId)
                        .SetProperty(r => r.SessionEndedAtUtc, r => r.SessionEndedAtUtc ?? signingClosedAt)
                        .SetProperty(r => r.Version, r => r.Version + 1),
                ct
            );
        await db
            .Appointments.Where(x =>
                x.OrganizationId == organizationId
                && x.PatientId == patientId
                && x.PortalRequestOwnerId != null
            )
            .ExecuteUpdateAsync(x => x.SetProperty(a => a.PortalRequestOwnerId, (string?)null), ct);
        // Free-text reasons may hold identifiers: erase them while keeping the immutable
        // financial deltas, balances and settlement replay columns of the session pack ledger.
        await db
            .SessionPackLedgerEntries.Where(x =>
                EF.Property<Guid>(x, "OrganizationId") == organizationId
                && x.PatientId == patientId
                && x.Reason != null
            )
            .ExecuteUpdateAsync(x => x.SetProperty(e => e.Reason, (string?)null), ct);
        // Pre-intakes hold art. 9 data: anonymize every row of this patient in the organization, in place.
        var preIntakeNow = clock.GetUtcNow();
        foreach (
            var preIntake in await db
                .AppointmentPreIntakes.Where(x =>
                    x.OrganizationId == organizationId
                    && x.PatientId == patientId
                    && x.Status != PreIntakeStatus.Anonymized
                )
                .ToListAsync(ct)
        )
            preIntake.Anonymize(preIntakeNow);
        // The XD keeps this person's data: remember which customers not to import again, unlinked from the patient.
        var customers = await db
            .CustomerReferences.Where(x =>
                x.PatientId == patientId && EF.Property<Guid>(x, "OrganizationId") == organizationId
            )
            .Select(x => new { x.ConnectionId, x.CustomerId })
            .Distinct()
            .ToListAsync(ct);
        foreach (var connectionId in customers.Select(x => x.ConnectionId).Distinct().Order())
            await XdErasureLock.AcquireAsync(db, organizationId, connectionId, ct);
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
        if (!alreadyAnonymized)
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

    private async Task EraseOperationalTextAsync(Guid organizationId, Guid patientId, CancellationToken ct)
    {
        await db
            .Appointments.Where(x =>
                x.OrganizationId == organizationId
                && x.PatientId == patientId
                && (
                    x.AdministrativeNotes != null
                    || x.RescheduleRequestNote != null
                    || x.RescheduleRequestedAtUtc != null
                )
            )
            .ExecuteUpdateAsync(
                x =>
                    x.SetProperty(a => a.AdministrativeNotes, (string?)null)
                        .SetProperty(a => a.RescheduleRequestNote, (string?)null)
                        .SetProperty(a => a.RescheduleRequestedAtUtc, (DateTimeOffset?)null)
                        .SetProperty(a => a.Version, a => a.Version + 1),
                ct
            );
        await db
            .CashMovements.Where(x =>
                EF.Property<Guid>(x, "OrganizationId") == organizationId
                && x.SaleId == null
                && (
                    x.PatientId == patientId
                    || (
                        x.AppointmentId != null
                        && db.Appointments.Any(a =>
                            a.OrganizationId == organizationId
                            && a.Id == x.AppointmentId
                            && a.PatientId == patientId
                        )
                    )
                )
            )
            .ExecuteUpdateAsync(x => x.SetProperty(m => m.Description, "Descrição anonimizada"), ct);
        await db
            .Sales.Where(x =>
                EF.Property<Guid>(x, "OrganizationId") == organizationId
                && x.PatientId == patientId
                && x.VoidReason != null
            )
            .ExecuteUpdateAsync(x => x.SetProperty(s => s.VoidReason, "Motivo anonimizado"), ct);
    }
}
