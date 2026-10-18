using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Mappers;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Microsoft.AspNetCore.Http;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class ClinicRepository(ApplicationDbContext db, TimeProvider clock,
    GabineteFlow.Scheduling.Abstractions.AgendaAccessContext? access = null,
    Microsoft.AspNetCore.Http.IHttpContextAccessor? http = null,
    ITenantEstablishmentDirectory? directory = null,
    ITenantEntitlementService? entitlements = null) : IClinicRepository
{
    public async Task<Guid> GetOrganizationIdAsync(Guid clinic, CancellationToken ct) =>
        await OrganizationScope(clinic).Select(x => (Guid?)x).SingleOrDefaultAsync(ct)
        ?? throw new DomainException("O gabinete não tem organização operacional definida.");

    private Guid? SessionOrganization => http?.HttpContext?.Features.Get<TenantExecutionContext>()?.OrganizationId;

    private IQueryable<Guid> OrganizationScope(Guid clinic)
    {
        var authorizedOrganization = SessionOrganization;
        return db.ClinicOrganizations.Where(c => c.ClinicId == clinic
            && (authorizedOrganization == null || c.OrganizationId == authorizedOrganization)).Select(c => c.OrganizationId);
    }

    private IQueryable<Patient> OrganizationPatients(Guid clinic) => db.Patients.Where(p => OrganizationScope(clinic).Contains(p.OrganizationId));

    private static string TaxSearch(string query) => query.Length <= 30 ? Patient.NormalizeTaxNumber(query) ?? query : query;

    private async Task<Guid[]> AuthorizedHistoryClinics(Guid clinic, CancellationToken ct, bool clinical = false)
    {
        var tenant = http?.HttpContext?.Features.Get<TenantExecutionContext>();
        if (tenant is null) return [clinic];
        if (directory is null || entitlements is null) throw new UnauthorizedAccessException("Diretório de acessos indisponível.");
        var result = new List<Guid>();
        foreach (var item in (await directory.ListAsync(tenant.UserId, ct)).Where(x => x.OrganizationId == tenant.OrganizationId))
        {
            var permission = await entitlements.ResolveContextAsync(tenant.UserId, item.Id, ct);
            if (permission.Status == TenantResolutionStatus.Authorized
                && permission.Context is { UserRole: "Admin" or "Reception" } allowed && allowed.OrganizationId == tenant.OrganizationId
                && (!clinical || allowed.UserRole == "Admin"))
                result.Add(item.Id);
        }
        return result.ToArray();
    }
    public Task<PagedResult<Patient>> PatientsPageAsync(
        Guid clinic,
        string query,
        int page,
        int pageSize,
        CancellationToken ct
    ) =>
        PageAsync(
            OrganizationPatients(clinic).AsNoTracking()
                .Where(x =>
                    (
                        query == ""
                        || EF.Functions.ILike(x.Name, $"%{query}%")
                        || (x.TaxNumber != null && x.TaxNumber.Contains(TaxSearch(query)))
                        || (x.Phone != null && x.Phone.Contains(query))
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
        OrganizationPatients(clinic).AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);

    public async Task<IReadOnlyList<Patient>> SearchPatientsAsync(
        Guid clinic,
        string query,
        int page,
        CancellationToken ct
    ) =>
        await OrganizationPatients(clinic).AsNoTracking()
            .Where(x =>
                (
                    query == ""
                    || EF.Functions.ILike(x.Name, $"%{query}%")
                    || (x.TaxNumber != null && x.TaxNumber.Contains(TaxSearch(query)))
                    || (x.Phone != null && x.Phone.Contains(query))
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
            .SingleOrDefaultAsync(x => x.ClinicId == clinic && x.PatientId == patient
                && OrganizationScope(clinic).Contains(EF.Property<Guid>(x, "OrganizationId")), ct);

    public async Task AddPatientAsync(
        Patient patient,
        ExternalCustomerReference? reference,
        ClinicContext context,
        CancellationToken ct
    )
    {
        if (patient.OrganizationId != await GetOrganizationIdAsync(context.ClinicId, ct)) throw new NotFoundException();
        db.Patients.Add(patient);
        if (reference is not null)
            db.CustomerReferences.Add(reference);
        Audit(
            context.ClinicId,
            context.ActorId,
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
        (
            await db
                .CustomerReferences.AsNoTracking()
                .Where(x => x.ClinicId == clinic && x.ConnectionId == connectionId)
                .Select(x => x.CustomerId)
                .ToListAsync(ct)
        ).ToHashSet();

    public async Task<IReadOnlySet<string>> GetLinkedCustomerKeysAsync(
        Guid clinic,
        Guid connectionId,
        CancellationToken ct
    ) =>
        (
            await db
                .CustomerReferences.AsNoTracking()
                .Where(x => x.ClinicId == clinic && x.ConnectionId == connectionId)
                .Select(x => x.CustomerKey)
                .ToListAsync(ct)
        ).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public async Task AddPatientsBatchAsync(
        IReadOnlyList<(Patient patient, ExternalCustomerReference reference)> items,
        string actor,
        CancellationToken ct
    )
    {
        if (items.Count == 0)
            return;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        foreach (var (patient, reference) in items)
        {
            db.Patients.Add(patient);
            db.CustomerReferences.Add(reference);
            if (patient.OrganizationId != await GetOrganizationIdAsync(reference.ClinicId, ct)) throw new NotFoundException();
            Audit(reference.ClinicId, actor, "Patient.ImportedFromXd", patient.Id);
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
            .Where(x => x.ClinicId == clinic && (access == null || !access.OwnAgendaOnly || x.Id == access.PractitionerId))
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
        if (access?.OwnAgendaOnly == true && appointment.PractitionerId != access.PractitionerId)
            throw new NotFoundException();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Serialize retries of the same intention across API instances. Otherwise concurrent
        // inserts can deadlock between the exclusion constraints and the idempotency index.
        var requestIdentity = $"{context.ClinicId}:{context.ActorId}:{key}";
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({requestIdentity}, 0))",
            ct
        );
        var existing = await ReplayAsync(context, key, hash, ct);
        if (existing is not null)
        {
            await transaction.CommitAsync(ct);
            return existing;
        }
        await AvailabilityRepository.LockAsync(db, context.ClinicId, appointment.PractitionerId, ct);
        var staff = await StaffConcurrency.ResolveAndLockAsync(db, appointment, ct);
        await AvailabilityRepository.LockPatientAsync(db, context.ClinicId, appointment.PatientId, ct);
        if (staff is not null) await StaffConcurrency.EnsureAvailableAsync(db, appointment, staff, ct);
        await AvailabilityRepository.EnsureAvailableAsync(
            db,
            context.ClinicId,
            appointment.PractitionerId,
            appointment.StartsAt,
            appointment.EndsAt,
            ct
        );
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
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var replay = await ReplayAsync(context, key, hash, ct);
            if (replay is not null)
                return replay;
            throw new ConflictException("O paciente ou profissional já tem uma marcação neste horário.");
        }
        await transaction.CommitAsync(ct);
        return new(
            await GetAppointmentAsync(context.ClinicId, appointment.Id, ct) ?? throw new NotFoundException(),
            false
        );
    }

    private IQueryable<AppointmentView> Views(IQueryable<Appointment> appointments) =>
        appointments
            .Where(x => SessionOrganization == null || x.OrganizationId == SessionOrganization)
            .AsNoTracking()
            .Join(
                db.Patients,
                appointment => new { appointment.OrganizationId, Id = appointment.PatientId },
                patient => new { patient.OrganizationId, patient.Id },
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
        Views(db.Appointments.Where(x => x.ClinicId == clinic && x.Id == id
            && (access == null || !access.OwnAgendaOnly || x.PractitionerId == access.PractitionerId))).SingleOrDefaultAsync(ct);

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
                        && (access == null || !access.OwnAgendaOnly || x.PractitionerId == access.PractitionerId)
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
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var resources =
            await db
                .Appointments.AsNoTracking()
                .Where(x => x.ClinicId == context.ClinicId && x.Id == id
                    && (access == null || !access.OwnAgendaOnly || x.PractitionerId == access.PractitionerId))
                .Select(x => new { x.PractitionerId, x.PatientId })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        await AvailabilityRepository.LockAsync(db, context.ClinicId, resources.PractitionerId, ct);
        var appointment =
            await db.Appointments.SingleOrDefaultAsync(x => x.ClinicId == context.ClinicId && x.Id == id
                && (access == null || !access.OwnAgendaOnly || x.PractitionerId == access.PractitionerId), ct)
            ?? throw new NotFoundException();
        if (appointment.Version != version)
            throw new StaleVersionException();
        var staff = await StaffConcurrency.ResolveAndLockAsync(db, appointment, ct);
        await AvailabilityRepository.LockPatientAsync(db, context.ClinicId, resources.PatientId, ct);
        update(appointment);
        if (
            action == "Appointment.Rescheduled"
            || appointment.Status
                is GabineteFlow.Domain.Enums.AppointmentStatus.Scheduled
                    or GabineteFlow.Domain.Enums.AppointmentStatus.Confirmed
        )
        {
            if (staff is not null) await StaffConcurrency.EnsureAvailableAsync(db, appointment, staff, ct);
            await AvailabilityRepository.EnsureAvailableAsync(
                db,
                context.ClinicId,
                appointment.PractitionerId,
                appointment.StartsAt,
                appointment.EndsAt,
                ct
            );
        }
        Audit(context.ClinicId, context.ActorId, action, appointment.Id);
        await Save(ct);
        await transaction.CommitAsync(ct);
        return await GetAppointmentAsync(context.ClinicId, id, ct) ?? throw new NotFoundException();
    }

    public async Task<CashMovementView> AddCashMovementAsync(
        ClinicContext context,
        CashMovement movement,
        CancellationToken ct
    )
    {
        await GetOrganizationIdAsync(context.ClinicId, ct);
        db.CashMovements.Add(movement);
        Audit(context.ClinicId, context.ActorId, "CashMovement.Created", movement.Id);
        await Save(ct);

        string? patientName = null;
        if (movement.PatientId.HasValue)
        {
            patientName = await OrganizationPatients(context.ClinicId).AsNoTracking()
                .Where(x => x.Id == movement.PatientId.Value)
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
        await db
            .CashMovements.AsNoTracking()
            .Where(m => m.ClinicId == clinic && m.CreatedAt >= from && m.CreatedAt <= to
                && (SessionOrganization == null || EF.Property<Guid>(m, "OrganizationId") == SessionOrganization))
            .OrderByDescending(m => m.CreatedAt)
            .ThenByDescending(m => m.Id)
            .GroupJoin(
                db.Patients.AsNoTracking(),
                m => new { OrganizationId = EF.Property<Guid>(m, "OrganizationId"), Id = m.PatientId },
                p => new { p.OrganizationId, Id = (Guid?)p.Id },
                (m, pGroup) => new { Movement = m, Patients = pGroup }
            )
            .SelectMany(
                x => x.Patients.DefaultIfEmpty(),
                (x, patient) =>
                    new CashMovementView(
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
            .ToListAsync(ct);

    public Task<ClinicalRecord?> GetClinicalRecordAsync(Guid clinic, Guid id, CancellationToken ct) =>
        db.ClinicalRecords.AsNoTracking().SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Id == id
            && OrganizationScope(clinic).Contains(EF.Property<Guid>(x, "OrganizationId")), ct);

    public async Task<IReadOnlyList<ClinicalRecord>> ListClinicalRecordsByPatientAsync(
        Guid clinic,
        Guid patientId,
        bool includeConfidential,
        CancellationToken ct
    )
    {
        if (await GetPatientAsync(clinic, patientId, ct) is null) throw new NotFoundException();
        var allowed = await AuthorizedHistoryClinics(clinic, ct, clinical: true);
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
            .ToListAsync(ct);
    }

    public async Task<ClinicalRecord> AddClinicalRecordAsync(
        ClinicalRecord record,
        string actor,
        CancellationToken ct
    )
    {
        db.ClinicalRecords.Add(record);
        Audit(record.ClinicId, actor, "ClinicalRecord.Created", record.Id);
        await Save(ct);
        return record;
    }

    public async Task<ClinicalRecord> UpdateClinicalRecordAsync(
        ClinicalRecord record,
        string actor,
        CancellationToken ct
    )
    {
        db.ClinicalRecords.Update(record);
        Audit(record.ClinicId, actor, "ClinicalRecord.Updated", record.Id);
        await Save(ct);
        return record;
    }

    public async Task<Patient> UpdatePatientAsync(
        ClinicContext context,
        Guid id,
        UpdatePatient request,
        CancellationToken ct
    )
    {
        var entity =
            await OrganizationPatients(context.ClinicId).SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new NotFoundException();
        if (entity.Version != request.Version)
            throw new ConflictException("O registo foi alterado. Atualize antes de guardar.");
        entity.Update(request.Name, request.Email, request.Phone, request.TaxNumber);
        Audit(context.ClinicId, context.ActorId, "Patient.Updated", id);
        await Save(ct);
        return entity;
    }

    public async Task<Service> UpdateServiceAsync(
        ClinicContext context,
        Guid id,
        UpdateService request,
        CancellationToken ct
    )
    {
        var entity =
            await db.Services.SingleOrDefaultAsync(x => x.ClinicId == context.ClinicId && x.Id == id, ct)
            ?? throw new NotFoundException();
        if (entity.Version != request.Version)
            throw new ConflictException("O registo foi alterado. Atualize antes de guardar.");
        entity.Update(request.Name, request.DurationMinutes, request.Price, request.TypeId);
        Audit(context.ClinicId, context.ActorId, "Service.Updated", id);
        await Save(ct);
        return entity;
    }

    public async Task<Practitioner> UpdatePractitionerAsync(
        ClinicContext context,
        Guid id,
        UpdatePractitioner request,
        CancellationToken ct
    )
    {
        var entity =
            await db.Practitioners.SingleOrDefaultAsync(x => x.ClinicId == context.ClinicId && x.Id == id, ct)
            ?? throw new NotFoundException();
        if (entity.Version != request.Version)
            throw new ConflictException("O registo foi alterado. Atualize antes de guardar.");
        entity.Update(request.Name, request.TypeId);
        Audit(context.ClinicId, context.ActorId, "Practitioner.Updated", id);
        await Save(ct);
        return entity;
    }

    public async Task<CatalogType> UpdateCatalogTypeAsync(
        ClinicContext context,
        Guid id,
        UpdateCatalogType request,
        CancellationToken ct
    )
    {
        var entity =
            await db.CatalogTypes.SingleOrDefaultAsync(x => x.ClinicId == context.ClinicId && x.Id == id, ct)
            ?? throw new NotFoundException();
        if (entity.Version != request.Version)
            throw new ConflictException("O registo foi alterado. Atualize antes de guardar.");
        entity.Rename(request.Name);
        Audit(context.ClinicId, context.ActorId, "CatalogType.Updated", id);
        await Save(ct);
        return entity;
    }

    public async Task<IReadOnlyList<CatalogType>> ListCatalogTypesAsync(Guid clinic, CancellationToken ct) =>
        await db
            .CatalogTypes.AsNoTracking()
            .Where(x => x.ClinicId == clinic)
            .OrderBy(x => x.Kind)
            .ThenBy(x => x.Name)
            .ToListAsync(ct);

    public Task<CatalogType?> GetCatalogTypeAsync(Guid clinic, Guid id, CancellationToken ct) =>
        db.CatalogTypes.AsNoTracking().SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Id == id, ct);

    public async Task AddCatalogTypeAsync(CatalogType type, string actor, CancellationToken ct)
    {
        db.CatalogTypes.Add(type);
        Audit(type.ClinicId, actor, "CatalogType.Created", type.Id);
        await Save(ct);
    }

    public async Task<PagedResult<PatientAppointmentHistoryItem>> PatientAppointmentHistoryAsync(Guid clinic, Guid patient, int page, int pageSize, CancellationToken ct)
    {
        if (access?.OwnAgendaOnly == true) throw new UnauthorizedAccessException();
        if (await GetPatientAsync(clinic, patient, ct) is null) throw new NotFoundException();
        var allowed = await AuthorizedHistoryClinics(clinic, ct);
        var query = db.Appointments.AsNoTracking().Where(x => x.PatientId == patient && allowed.Contains(x.ClinicId));
        var count = await query.CountAsync(ct);
        page = Math.Min(page, Math.Max(1, (int)Math.Ceiling(count / (double)pageSize)));
        var rows = await query.OrderByDescending(x => x.StartsAt).ThenBy(x => x.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var ids = rows.Select(x => x.Id).ToArray();
        var views = await Views(db.Appointments.Where(x => ids.Contains(x.Id))).ToDictionaryAsync(x => x.Id, ct);
        var clinics = await db.Clinics.Where(x => allowed.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        return new(rows.Select(x => new PatientAppointmentHistoryItem(x.ClinicId, clinics[x.ClinicId], views[x.Id])).ToArray(), page, pageSize, count);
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
