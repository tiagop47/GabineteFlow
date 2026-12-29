using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Mappers;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Persistence.Postgres;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class ClinicalRecordsRepository(
    ApplicationDbContext db,
    TimeProvider clock,
    AgendaAccessContext? access = null,
    ICallerContextAccessor? caller = null,
    IEstablishmentDirectory? directory = null,
    IEstablishmentAccessService? entitlements = null
) : IClinicalRecordsRepository
{
    private readonly ClinicOrganizationScope scope = new(db, caller);

    public Task<ClinicalRecord?> GetClinicalRecordAsync(Guid clinic, Guid id, CancellationToken ct)
    {
        return db
            .ClinicalRecords.AsNoTracking()
            .SingleOrDefaultAsync(
                x =>
                    x.ClinicId == clinic
                    && x.Id == id
                    && scope.Organizations(clinic).Contains(EF.Property<Guid>(x, "OrganizationId")),
                ct
            );
    }

    public async Task<IReadOnlyList<ClinicalRecordView>> ListClinicalRecordsByPatientAsync(
        Guid clinic,
        Guid patientId,
        bool includeConfidential,
        CancellationToken ct
    )
    {
        if (
            await scope.Patients(clinic).AsNoTracking().SingleOrDefaultAsync(x => x.Id == patientId, ct)
            is null
        )
        {
            throw new NotFoundException();
        }

        var allowed = await ClinicRepositorySupport.AuthorizedHistoryClinicsAsync(
            clinic,
            caller,
            access,
            directory,
            entitlements,
            ct,
            true
        );
        var query = db
            .ClinicalRecords.AsNoTracking()
            .Where(x => allowed.Contains(x.ClinicId) && x.PatientId == patientId);

        if (!includeConfidential)
        {
            query = query.Where(x => !x.IsConfidential);
        }

        return await query
            .OrderByDescending(x => x.RecordedAt)
            .ThenByDescending(x => x.CreatedAt)
            .Select(ClinicMappers.AsClinicalRecordView)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<PatientPreIntakeExport>> ListPatientPreIntakesAsync(
        Guid clinic,
        Guid patientId,
        CancellationToken ct
    )
    {
        var allowed = await ClinicRepositorySupport.AuthorizedHistoryClinicsAsync(
            clinic,
            caller,
            access,
            directory,
            entitlements,
            ct,
            true
        );
        return await db
            .AppointmentPreIntakes.AsNoTracking()
            .Where(x => allowed.Contains(x.ClinicId) && x.PatientId == patientId)
            .OrderByDescending(x => x.UpdatedAtUtc)
            .Select(x => new PatientPreIntakeExport(
                x.Id,
                x.ClinicId,
                x.AppointmentId,
                x.Status,
                x.MainReason,
                x.AllergiesOrContraindications,
                x.CurrentMedicationOrConditions,
                x.AdditionalNotes,
                x.ConsentAcceptedAtUtc,
                x.ConsentVersion,
                x.ConsentRevokedAtUtc,
                x.SubmittedAtUtc,
                x.UpdatedAtUtc,
                x.PortalRequestOwnerId
            ))
            .ToListAsync(ct);
    }

    public async Task<ClinicalRecord> AddClinicalRecordAsync(
        ClinicalRecord record,
        string actor,
        CancellationToken ct
    )
    {
        db.ClinicalRecords.Add(record);
        ClinicRepositorySupport.Audit(db, clock, record.ClinicId, actor, "ClinicalRecord.Created", record.Id);
        await ClinicRepositorySupport.SaveAsync(db, ct);
        return record;
    }

    public async Task<ClinicalRecord> AddIdempotentClinicalRecordAsync(
        ClinicContext context,
        string keyHash,
        string requestHash,
        Func<Task<ClinicalRecord>> create,
        CancellationToken ct
    )
    {
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        await db.Database.AdvisoryLockAsync(
            $"clinical-record:{context.ClinicId}:{context.ActorId}:{keyHash}",
            ct
        );
        var existing = await FindClinicalRecordSubmissionAsync(context, keyHash, ct);
        if (existing is not null)
        {
            if (existing.RequestHash != requestHash)
            {
                throw new ConflictException(ClinicPersistence.ClinicalRecordIdempotencyConflictMessage);
            }

            var replay =
                await GetClinicalRecordAsync(context.ClinicId, existing.ClinicalRecordId, ct)
                ?? throw new NotFoundException();
            if (transaction is not null)
            {
                await transaction.CommitAsync(ct);
            }

            return replay;
        }

        var created = await create();
        db.ClinicalRecordSubmissions.Add(
            new ClinicalRecordSubmission(
                context.ClinicId,
                context.ActorId,
                keyHash,
                requestHash,
                created.Id,
                clock.GetUtcNow()
            )
        );
        db.ClinicalRecords.Add(created);
        ClinicRepositorySupport.Audit(
            db,
            clock,
            created.ClinicId,
            context.ActorId,
            "ClinicalRecord.Created",
            created.Id
        );
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ClinicPersistence.IsClinicalRecordSubmissionConflict(ex))
        {
            if (transaction is null)
            {
                throw new ConflictException(ClinicPersistence.ClinicalRecordIdempotencyConflictMessage);
            }

            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var raced = await FindClinicalRecordSubmissionAsync(context, keyHash, ct);
            if (raced is not null && raced.RequestHash == requestHash)
            {
                return await GetClinicalRecordAsync(context.ClinicId, raced.ClinicalRecordId, ct)
                    ?? throw new NotFoundException();
            }

            throw new ConflictException(ClinicPersistence.ClinicalRecordIdempotencyConflictMessage);
        }

        var record =
            await GetClinicalRecordAsync(context.ClinicId, created.Id, ct) ?? throw new NotFoundException();
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        return record;
    }

    public async Task<ClinicalRecord> UpdateClinicalRecordAsync(
        ClinicalRecord record,
        string actor,
        CancellationToken ct
    )
    {
        db.ClinicalRecords.Update(record);
        db.Entry(record).Property(x => x.Version).OriginalValue = record.Version - 1;
        ClinicRepositorySupport.Audit(db, clock, record.ClinicId, actor, "ClinicalRecord.Updated", record.Id);
        await ClinicRepositorySupport.SaveAsync(db, ct);
        return record;
    }

    private Task<ClinicalRecordSubmission?> FindClinicalRecordSubmissionAsync(
        ClinicContext context,
        string keyHash,
        CancellationToken ct
    )
    {
        return db
            .ClinicalRecordSubmissions.AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.ClinicId == context.ClinicId && x.ActorId == context.ActorId && x.KeyHash == keyHash,
                ct
            );
    }
}
