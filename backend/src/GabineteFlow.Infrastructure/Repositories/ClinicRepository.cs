using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Mappers;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class ClinicRepository(ApplicationDbContext db, TimeProvider clock) : IClinicRepository
{
    public Task<PagedResult<Patient>> PatientsPageAsync(
        Guid clinic,
        string query,
        int page,
        int pageSize,
        CancellationToken ct
    ) =>
        PageAsync(
            db.Patients.AsNoTracking()
                .Where(x =>
                    x.ClinicId == clinic
                    && (
                        query == ""
                        || EF.Functions.ILike(x.Name, $"%{query}%")
                        || (x.TaxNumber != null && x.TaxNumber.Contains(query))
                    )
                )
                .OrderBy(x => x.Name)
                .ThenBy(x => x.Id),
            page,
            pageSize,
            ct
        );

    public Task<PagedResult<Service>> ServicesPageAsync(
        Guid clinic,
        string query,
        int page,
        int pageSize,
        CancellationToken ct
    ) =>
        PageAsync(
            db.Services.AsNoTracking()
                .Where(x => x.ClinicId == clinic && (query == "" || EF.Functions.ILike(x.Name, $"%{query}%")))
                .OrderBy(x => x.Name)
                .ThenBy(x => x.Id),
            page,
            pageSize,
            ct
        );

    public Task<PagedResult<Practitioner>> PractitionersPageAsync(
        Guid clinic,
        string query,
        int page,
        int pageSize,
        CancellationToken ct
    ) =>
        PageAsync(
            db.Practitioners.AsNoTracking()
                .Where(x => x.ClinicId == clinic && (query == "" || EF.Functions.ILike(x.Name, $"%{query}%")))
                .OrderBy(x => x.Name)
                .ThenBy(x => x.Id),
            page,
            pageSize,
            ct
        );

    private static async Task<PagedResult<T>> PageAsync<T>(
        IOrderedQueryable<T> query,
        int page,
        int pageSize,
        CancellationToken ct
    )
    {
        var total = await query.CountAsync(ct);
        if (total == 0)
            return new([], 1, pageSize, 0);

        var last = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        page = Math.Clamp(page, 1, last);
        var items = await query.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new(items, page, pageSize, total);
    }

    public async Task<WorkspaceView> GetWorkspaceAsync(Guid clinic, CancellationToken ct) =>
        await db
            .Clinics.AsNoTracking()
            .Where(c => c.Id == clinic)
            .Select(c => new WorkspaceView(c.Id, c.Name, c.TimeZone))
            .SingleOrDefaultAsync(ct)
        ?? throw new NotFoundException();

    public async Task<WorkspaceView> UpdateWorkspaceAsync(
        ClinicContext context,
        UpdateWorkspace request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var updated = await db
            .Clinics.Where(c =>
                c.Id == context.ClinicId
                && c.Name == request.OriginalName
                && c.TimeZone == request.OriginalTimeZone
            )
            .ExecuteUpdateAsync(
                set =>
                    set.SetProperty(c => c.Name, request.Name).SetProperty(c => c.TimeZone, request.TimeZone),
                ct
            );
        if (updated != 1)
            throw new ConflictException("O espaço de trabalho foi alterado. Atualize antes de guardar.");
        Audit(context.ClinicId, context.ActorId, "Workspace.Updated", context.ClinicId);
        await Save(ct);
        await transaction.CommitAsync(ct);
        return new(context.ClinicId, request.Name, request.TimeZone);
    }

    public Task<Patient?> GetPatientAsync(Guid clinic, Guid id, CancellationToken ct) =>
        db.Patients.AsNoTracking().SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Id == id, ct);

    public async Task<IReadOnlyList<Patient>> SearchPatientsAsync(
        Guid clinic,
        string query,
        int page,
        CancellationToken ct
    ) =>
        await db
            .Patients.AsNoTracking()
            .Where(x =>
                x.ClinicId == clinic
                && (
                    query == ""
                    || EF.Functions.ILike(x.Name, $"%{query}%")
                    || (x.TaxNumber != null && x.TaxNumber.Contains(query))
                )
            )
            .OrderBy(x => x.Name)
            .ThenBy(x => x.Id)
            .Skip((page - 1) * 30)
            .Take(30)
            .ToListAsync(ct);

    public Task<ExternalCustomerReference?> GetReferenceAsync(
        Guid clinic,
        Guid patient,
        CancellationToken ct
    ) =>
        db
            .CustomerReferences.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == clinic && x.PatientId == patient, ct);

    public async Task AddPatientAsync(
        Patient patient,
        ExternalCustomerReference? reference,
        string actor,
        CancellationToken ct
    )
    {
        db.Patients.Add(patient);
        if (reference is not null)
            db.CustomerReferences.Add(reference);
        Audit(
            patient.ClinicId,
            actor,
            reference is null ? "Patient.Created" : "Patient.ImportedFromXd",
            patient.Id
        );
        await Save(ct);
    }

    public async Task<IReadOnlySet<int>> GetLinkedCustomerIdsAsync(
        Guid clinic,
        Guid connectionId,
        CancellationToken ct
    ) =>
        (await db.CustomerReferences.AsNoTracking()
            .Where(x => x.ClinicId == clinic && x.ConnectionId == connectionId)
            .Select(x => x.CustomerId)
            .ToListAsync(ct))
        .ToHashSet();

    public async Task<IReadOnlySet<string>> GetLinkedCustomerKeysAsync(
        Guid clinic,
        Guid connectionId,
        CancellationToken ct
    ) =>
        (await db.CustomerReferences.AsNoTracking()
            .Where(x => x.ClinicId == clinic && x.ConnectionId == connectionId)
            .Select(x => x.CustomerKey)
            .ToListAsync(ct))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    public async Task AddPatientsBatchAsync(
        IReadOnlyList<(Patient patient, ExternalCustomerReference reference)> items,
        string actor,
        CancellationToken ct
    )
    {
        if (items.Count == 0) return;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        foreach (var (patient, reference) in items)
        {
            db.Patients.Add(patient);
            db.CustomerReferences.Add(reference);
            Audit(patient.ClinicId, actor, "Patient.ImportedFromXd", patient.Id);
        }
        await Save(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task LinkCustomerAsync(
        ExternalCustomerReference reference,
        string actor,
        CancellationToken ct
    )
    {
        var current = await GetReferenceAsync(reference.ClinicId, reference.PatientId, ct);
        if (current is not null)
        {
            if (
                current.ConnectionId == reference.ConnectionId
                && current.CustomerId == reference.CustomerId
                && current.CustomerKey == reference.CustomerKey
            )
                return;
            throw new ConflictException("O paciente já tem uma ligação XD. A substituição exige revisão.");
        }
        db.CustomerReferences.Add(reference);
        Audit(reference.ClinicId, actor, "Patient.LinkedToXd", reference.PatientId);
        await Save(ct);
    }

    public Task<Service?> GetServiceAsync(Guid clinic, Guid id, CancellationToken ct) =>
        db.Services.AsNoTracking().SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Id == id, ct);

    public Task<Practitioner?> GetPractitionerAsync(Guid clinic, Guid id, CancellationToken ct) =>
        db.Practitioners.AsNoTracking().SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Id == id, ct);

    public async Task<IReadOnlyList<Service>> ListServicesAsync(Guid clinic, CancellationToken ct) =>
        await db
            .Services.AsNoTracking()
            .Where(x => x.ClinicId == clinic)
            .OrderBy(x => x.Name)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Practitioner>> ListPractitionersAsync(
        Guid clinic,
        CancellationToken ct
    ) =>
        await db
            .Practitioners.AsNoTracking()
            .Where(x => x.ClinicId == clinic)
            .OrderBy(x => x.Name)
            .ToListAsync(ct);

    public async Task AddServiceAsync(Service service, string actor, CancellationToken ct)
    {
        db.Services.Add(service);
        Audit(service.ClinicId, actor, "Service.Created", service.Id);
        await Save(ct);
    }

    public async Task AddPractitionerAsync(Practitioner practitioner, string actor, CancellationToken ct)
    {
        db.Practitioners.Add(practitioner);
        Audit(practitioner.ClinicId, actor, "Practitioner.Created", practitioner.Id);
        await Save(ct);
    }

    public async Task<CreatedAppointment?> ReplayAsync(
        ClinicContext context,
        string key,
        string hash,
        CancellationToken ct
    )
    {
        var record = await db
            .IdempotencyRecords.AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.ClinicId == context.ClinicId && x.ActorId == context.ActorId && x.Key == key,
                ct
            );
        if (record is null)
            return null;
        if (record.RequestHash != hash)
            throw new ConflictException("Idempotency-Key já usada com dados diferentes.");
        return new(
            await GetAppointmentAsync(context.ClinicId, record.AppointmentId, ct)
                ?? throw new NotFoundException(),
            true
        );
    }

    public async Task<CreatedAppointment> AddAppointmentAsync(
        Appointment appointment,
        ClinicContext context,
        string key,
        string hash,
        CancellationToken ct
    )
    {
        // One transaction for appointment, request identity and audit. Constraints arbitrate concurrent requests.
        db.Appointments.Add(appointment);
        db.IdempotencyRecords.Add(new(context.ClinicId, context.ActorId, key, hash, appointment.Id));
        Audit(context.ClinicId, context.ActorId, "Appointment.Created", appointment.Id);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: "23505" or "23P01" })
        {
            db.ChangeTracker.Clear();
            var replay = await ReplayAsync(context, key, hash, ct);
            if (replay is not null)
                return replay;
            throw new ConflictException("O paciente ou profissional já tem uma marcação neste horário.");
        }
        return new(
            await GetAppointmentAsync(context.ClinicId, appointment.Id, ct) ?? throw new NotFoundException(),
            false
        );
    }

    private IQueryable<AppointmentView> Views(IQueryable<Appointment> appointments) =>
        appointments
            .AsNoTracking()
            .Join(
                db.Patients,
                appointment => new { appointment.ClinicId, Id = appointment.PatientId },
                patient => new { patient.ClinicId, patient.Id },
                (appointment, patient) => new { Appointment = appointment, Patient = patient }
            )
            .Join(
                db.Practitioners,
                item => new { item.Appointment.ClinicId, Id = item.Appointment.PractitionerId },
                practitioner => new { practitioner.ClinicId, practitioner.Id },
                (item, practitioner) =>
                    new
                    {
                        item.Appointment,
                        item.Patient,
                        Practitioner = practitioner,
                    }
            )
            .OrderBy(item => item.Appointment.StartsAt)
            .ThenBy(item => item.Appointment.Id)
            .Select(item => item.Appointment.ToDto(item.Patient.Name, item.Practitioner.Name));

    public Task<AppointmentView?> GetAppointmentAsync(Guid clinic, Guid id, CancellationToken ct) =>
        Views(db.Appointments.Where(x => x.ClinicId == clinic && x.Id == id)).SingleOrDefaultAsync(ct);

    public async Task<IReadOnlyList<AppointmentView>> ListAppointmentsAsync(
        Guid clinic,
        DateTimeOffset from,
        DateTimeOffset to,
        Guid? patient,
        CancellationToken ct
    ) =>
        await Views(
                db.Appointments.Where(x =>
                        x.ClinicId == clinic
                        && x.StartsAt < to
                        && x.EndsAt > from
                        && (patient == null || x.PatientId == patient)
                    )
                    .OrderBy(x => x.StartsAt)
                    .ThenBy(x => x.Id)
                    .Take(1000)
            )
            .ToListAsync(ct);

    public async Task<AppointmentView> UpdateAppointmentAsync(
        ClinicContext context,
        Guid id,
        int version,
        Action<Appointment> update,
        string action,
        CancellationToken ct
    )
    {
        var appointment =
            await db.Appointments.SingleOrDefaultAsync(x => x.ClinicId == context.ClinicId && x.Id == id, ct)
            ?? throw new NotFoundException();
        if (appointment.Version != version)
            throw new StaleVersionException();
        update(appointment);
        Audit(context.ClinicId, context.ActorId, action, appointment.Id);
        await Save(ct);
        return await GetAppointmentAsync(context.ClinicId, id, ct) ?? throw new NotFoundException();
    }

    public async Task<CashMovementView> AddCashMovementAsync(
        ClinicContext context,
        CashMovement movement,
        CancellationToken ct
    )
    {
        db.CashMovements.Add(movement);
        Audit(context.ClinicId, context.ActorId, "CashMovement.Created", movement.Id);
        await Save(ct);

        string? patientName = null;
        if (movement.PatientId.HasValue)
        {
            patientName = await db.Patients.AsNoTracking()
                .Where(x => x.ClinicId == context.ClinicId && x.Id == movement.PatientId.Value)
                .Select(x => x.Name)
                .SingleOrDefaultAsync(ct);
        }

        return new(
            movement.Id,
            movement.AppointmentId,
            movement.PatientId,
            patientName,
            movement.Type,
            movement.Method,
            movement.Amount,
            movement.Description,
            movement.CreatedAt,
            movement.CreatedBy
        );
    }

    public async Task<IReadOnlyList<CashMovementView>> ListCashMovementsAsync(
        Guid clinic,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct
    ) =>
        await db.CashMovements.AsNoTracking()
            .Where(m => m.ClinicId == clinic && m.CreatedAt >= from && m.CreatedAt <= to)
            .GroupJoin(
                db.Patients.AsNoTracking(),
                m => new { m.ClinicId, Id = m.PatientId },
                p => new { p.ClinicId, Id = (Guid?)p.Id },
                (m, pGroup) => new { Movement = m, Patients = pGroup }
            )
            .SelectMany(
                x => x.Patients.DefaultIfEmpty(),
                (x, patient) => new CashMovementView(
                    x.Movement.Id,
                    x.Movement.AppointmentId,
                    x.Movement.PatientId,
                    patient != null ? patient.Name : null,
                    x.Movement.Type,
                    x.Movement.Method,
                    x.Movement.Amount,
                    x.Movement.Description,
                    x.Movement.CreatedAt,
                    x.Movement.CreatedBy
                )
            )
            .OrderByDescending(m => m.CreatedAt)
            .ToListAsync(ct);

    public Task<ClinicalRecord?> GetClinicalRecordAsync(Guid clinic, Guid id, CancellationToken ct) =>
        db.ClinicalRecords.AsNoTracking().SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Id == id, ct);

    public async Task<IReadOnlyList<ClinicalRecord>> ListClinicalRecordsByPatientAsync(
        Guid clinic,
        Guid patientId,
        bool includeConfidential,
        CancellationToken ct
    )
    {
        var query = db.ClinicalRecords
            .AsNoTracking()
            .Where(x => x.ClinicId == clinic && x.PatientId == patientId);

        if (!includeConfidential)
        {
            query = query.Where(x => !x.IsConfidential);
        }

        return await query
            .OrderByDescending(x => x.RecordedAt)
            .ThenByDescending(x => x.CreatedAt)
            .ToListAsync(ct);
    }

    public async Task<ClinicalRecord> AddClinicalRecordAsync(ClinicalRecord record, string actor, CancellationToken ct)
    {
        db.ClinicalRecords.Add(record);
        Audit(record.ClinicId, actor, "ClinicalRecord.Created", record.Id);
        await Save(ct);
        return record;
    }

    public async Task<ClinicalRecord> UpdateClinicalRecordAsync(ClinicalRecord record, string actor, CancellationToken ct)
    {
        db.ClinicalRecords.Update(record);
        Audit(record.ClinicId, actor, "ClinicalRecord.Updated", record.Id);
        await Save(ct);
        return record;
    }

    private void Audit(Guid clinic, string actor, string action, Guid resource) =>
        db.AuditEntries.Add(new(clinic, actor, action, resource, clock.GetUtcNow()));

    private async Task Save(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" })
        {
            throw new ConflictException("Já existe uma associação para este cliente ou paciente.");
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23P01" })
        {
            throw new ConflictException("O paciente ou profissional já tem uma marcação neste horário.");
        }
    }
}
