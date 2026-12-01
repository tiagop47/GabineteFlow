using System.Globalization;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Mappers;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class ClinicRepository(
    ApplicationDbContext db,
    TimeProvider clock,
    GabineteFlow.Scheduling.Abstractions.AgendaAccessContext? access = null,
    Microsoft.AspNetCore.Http.IHttpContextAccessor? http = null,
    IEstablishmentDirectory? directory = null,
    IEstablishmentAccessService? entitlements = null
) : IClinicRepository
{
    public async Task<Guid> GetOrganizationIdAsync(Guid clinic, CancellationToken ct) =>
        await OrganizationScope(clinic).Select(x => (Guid?)x).SingleOrDefaultAsync(ct)
        ?? throw new DomainException("O gabinete não tem organização operacional definida.");

    private bool CanAuthorizeClinicalAccess =>
        http?.HttpContext?.User.IsInRole("Admin") == true
        || http?.HttpContext?.User.IsInRole("Reception") == true;

    private Guid? SessionOrganization =>
        http?.HttpContext?.Features.Get<EstablishmentExecutionContext>()?.OrganizationId;

    private IQueryable<Guid> OrganizationScope(Guid clinic)
    {
        var authorizedOrganization = SessionOrganization;
        return db
            .ClinicOrganizations.Where(c =>
                c.ClinicId == clinic
                && (authorizedOrganization == null || c.OrganizationId == authorizedOrganization)
            )
            .Select(c => c.OrganizationId);
    }

    private IQueryable<Patient> OrganizationPatients(Guid clinic) =>
        db.Patients.Where(p => OrganizationScope(clinic).Contains(p.OrganizationId));

    private static string TaxSearch(string query) =>
        query.Length <= 30 ? Patient.NormalizeTaxNumber(query) ?? query : query;

    public async Task<IReadOnlyList<Guid>> AuthorizedHistoryClinicsAsync(
        Guid clinic,
        CancellationToken ct,
        bool clinical = false
    )
    {
        var tenant = http?.HttpContext?.Features.Get<EstablishmentExecutionContext>();
        if (tenant is null)
            return [clinic];
        // A practitioner's clinical access (already limited to own patients by PatientPrivacyService) covers this clinic only.
        if (clinical && access?.OwnAgendaOnly == true)
            return [clinic];
        if (directory is null || entitlements is null)
            throw new UnauthorizedAccessException("Diretório de acessos indisponível.");
        return (await entitlements.ResolveAllAsync(tenant.UserId, ct))
            .Where(x =>
                x.OrganizationId == tenant.OrganizationId
                && (x.UserRole is "Admin" or "Reception")
                && (!clinical || x.UserRole == "Admin")
            )
            .Select(x => x.EstablishmentId)
            .ToArray();
    }

    public Task<PagedResult<PatientView>> PatientsPageAsync(
        Guid clinic,
        string query,
        int page,
        int pageSize,
        CancellationToken ct,
        bool archived = false
    ) =>
        PageAsync(
            OrganizationPatients(clinic)
                .AsNoTracking()
                .Where(x =>
                    (archived ? !x.Active && !x.IsAnonymized && x.ArchivedUtc != null : x.ArchivedUtc == null)
                    && (
                        query == ""
                        || EF.Functions.ILike(
                            ApplicationDbContext.Unaccent(x.Name),
                            ApplicationDbContext.Unaccent($"%{query}%")
                        )
                        || (x.TaxNumber != null && x.TaxNumber.Contains(TaxSearch(query)))
                        || (x.Phone != null && x.Phone.Contains(query))
                    )
                )
                .OrderBy(x => x.Name)
                .ThenBy(x => x.Id)
                .Select(ClinicMappers.AsPatientView),
            page,
            pageSize,
            ct
        );

    public Task<PagedResult<ServiceView>> ServicesPageAsync(
        Guid clinic,
        string query,
        int page,
        int pageSize,
        bool? active,
        CancellationToken ct
    ) =>
        PageAsync(
            db.Services.AsNoTracking()
                .Where(x =>
                    x.ClinicId == clinic
                    && (active == null || x.Active == active)
                    && (
                        query == ""
                        || EF.Functions.ILike(
                            ApplicationDbContext.Unaccent(x.Name),
                            ApplicationDbContext.Unaccent($"%{query}%")
                        )
                    )
                )
                .OrderBy(x => x.Name)
                .ThenBy(x => x.Id)
                .Select(ClinicMappers.AsServiceView),
            page,
            pageSize,
            ct
        );

    public Task<PagedResult<PractitionerView>> PractitionersPageAsync(
        Guid clinic,
        string query,
        int page,
        int pageSize,
        CancellationToken ct
    ) =>
        PageAsync(
            db.Practitioners.AsNoTracking()
                .Where(x =>
                    x.ClinicId == clinic
                    && (
                        query == ""
                        || EF.Functions.ILike(
                            ApplicationDbContext.Unaccent(x.Name),
                            ApplicationDbContext.Unaccent($"%{query}%")
                        )
                    )
                )
                .OrderBy(x => x.Name)
                .ThenBy(x => x.Id)
                .Select(ClinicMappers.AsPractitionerView),
            page,
            pageSize,
            ct
        );

    // The caller orders the query before projecting: pages must be stable.
    private static async Task<PagedResult<T>> PageAsync<T>(
        IQueryable<T> query,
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
            .Select(c => new WorkspaceView(
                c.Id,
                c.Name,
                c.TimeZone,
                c.TicketWidthMm,
                c.Version,
                db.OnlineBookingSettings.AsNoTracking()
                    .Where(s => s.ClinicId == clinic && s.Enabled && !string.IsNullOrWhiteSpace(s.Slug))
                    .Select(s => (string?)s.Slug)
                    .SingleOrDefault()
            ))
            .SingleOrDefaultAsync(ct)
        ?? throw new NotFoundException();

    public async Task<WorkspaceView> UpdateWorkspaceAsync(
        ClinicContext context,
        UpdateWorkspace request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var query = db.Clinics.Where(c => c.Id == context.ClinicId);
        if (request.Version.HasValue)
        {
            var expectedVersion = request.Version.Value;
            query = query.Where(c => c.Version == expectedVersion);
        }
        else
        {
            query = query.Where(c =>
                c.Name == request.OriginalName
                && c.TimeZone == request.OriginalTimeZone
                && (
                    !request.OriginalTicketWidthMm.HasValue
                    || c.TicketWidthMm == request.OriginalTicketWidthMm.Value
                )
            );
        }
        var updated = await query.ExecuteUpdateAsync(
            set =>
                set.SetProperty(c => c.Name, request.Name)
                    .SetProperty(c => c.TimeZone, request.TimeZone)
                    .SetProperty(c => c.TicketWidthMm, c => request.TicketWidthMm ?? c.TicketWidthMm)
                    .SetProperty(c => c.Version, c => c.Version + 1),
            ct
        );
        if (updated != 1)
            throw new StaleVersionException();
        Audit(context.ClinicId, context.ActorId, "Workspace.Updated", context.ClinicId);
        await Save(ct);
        await transaction.CommitAsync(ct);
        return await GetWorkspaceAsync(context.ClinicId, ct);
    }

    public Task<Patient?> GetPatientAsync(Guid clinic, Guid id, CancellationToken ct) =>
        OrganizationPatients(clinic).AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);

    public Task<bool> HasXdReferenceAsync(Guid organizationId, Guid patientId, CancellationToken ct) =>
        db.CustomerReferences.AnyAsync(
            x =>
                x.PatientId == patientId
                && db.ClinicOrganizations.Any(c =>
                    c.ClinicId == x.ClinicId && c.OrganizationId == organizationId
                ),
            ct
        );

    public async Task<IReadOnlyList<PatientView>> SearchPatientsAsync(
        Guid clinic,
        string query,
        int page,
        CancellationToken ct
    ) =>
        await OrganizationPatients(clinic)
            .AsNoTracking()
            .Where(x =>
                x.ArchivedUtc == null
                && (
                    query == ""
                    || EF.Functions.ILike(
                        ApplicationDbContext.Unaccent(x.Name),
                        ApplicationDbContext.Unaccent($"%{query}%")
                    )
                    || (x.TaxNumber != null && x.TaxNumber.Contains(TaxSearch(query)))
                    || (x.Phone != null && x.Phone.Contains(query))
                )
            )
            .OrderBy(x => x.Name)
            .ThenBy(x => x.Id)
            .Select(ClinicMappers.AsPatientView)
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
            .SingleOrDefaultAsync(
                x =>
                    x.ClinicId == clinic
                    && x.PatientId == patient
                    && OrganizationScope(clinic).Contains(EF.Property<Guid>(x, "OrganizationId")),
                ct
            );

    private const string ErasedXdCustomerMessage =
        "Os dados deste cliente XD foram anonimizados a pedido do titular e não podem ser importados.";

    public async Task AddPatientAsync(
        Patient patient,
        ExternalCustomerReference? reference,
        ClinicContext context,
        CancellationToken ct
    )
    {
        var orgId = await GetOrganizationIdAsync(context.ClinicId, ct);
        if (patient.OrganizationId != orgId)
            throw new NotFoundException();
        await using var transaction =
            reference is not null && db.Database.CurrentTransaction is null
                ? await db.Database.BeginTransactionAsync(ct)
                : null;
        if (reference is not null)
        {
            await XdErasureLock.AcquireAsync(db, orgId, reference.ConnectionId, ct);
            if (
                await db.ErasedXdCustomers.AnyAsync(
                    x =>
                        x.OrganizationId == orgId
                        && x.ConnectionId == reference.ConnectionId
                        && x.CustomerId == reference.CustomerId,
                    ct
                )
            )
                throw new ConflictException(ErasedXdCustomerMessage);
        }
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
        if (transaction is not null)
            await transaction.CommitAsync(ct);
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

    public async Task<IReadOnlyList<XdContactLink>> GetXdContactLinksAsync(
        Guid clinic,
        Guid connectionId,
        CancellationToken ct
    ) =>
        await db
            .CustomerReferences.AsNoTracking()
            .Where(x =>
                x.ClinicId == clinic
                && x.ConnectionId == connectionId
                && x.Patient.Active
                && !x.Patient.IsAnonymized
            )
            .Select(x => new XdContactLink(
                x.Id,
                x.PatientId,
                x.CustomerId,
                x.CustomerKey,
                x.Patient.Phone,
                x.Patient.Email,
                x.ContactStates.ToList()
            ))
            .ToListAsync(ct);

    public async Task<bool> TryAcquireXdSyncLeaseAsync(
        Guid organizationId,
        Guid connectionId,
        string ownerId,
        TimeSpan duration,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.AdvisoryLockAsync($"xd-sync-lease:{organizationId:N}:{connectionId:N}", ct);
        var now = clock.GetUtcNow();
        var existing = await db.XdSyncLeases.SingleOrDefaultAsync(
            x => x.OrganizationId == organizationId && x.ConnectionId == connectionId,
            ct
        );
        if (existing is not null && existing.ExpiresAt > now)
        {
            await transaction.CommitAsync(ct);
            db.ChangeTracker.Clear();
            return false;
        }
        if (existing is not null)
            existing.Claim(ownerId, now, now + duration);
        else
            db.XdSyncLeases.Add(new XdSyncLease(organizationId, connectionId, ownerId, now, now + duration));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return true;
    }

    public async Task ReleaseXdSyncLeaseAsync(
        Guid organizationId,
        Guid connectionId,
        string ownerId,
        CancellationToken ct
    )
    {
        await db
            .XdSyncLeases.Where(x =>
                x.OrganizationId == organizationId && x.ConnectionId == connectionId && x.OwnerId == ownerId
            )
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.ExpiresAt, clock.GetUtcNow()), ct);
    }

    public async Task SaveXdContactStatesAsync(
        IReadOnlyCollection<XdContactState> states,
        CancellationToken ct
    )
    {
        if (states.Count == 0)
            return;
        try
        {
            await TrackXdContactStates(states, ct);
            await db.SaveChangesAsync(ct);
            foreach (var state in states)
                state.AcceptVersion();
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    public async Task<bool> ApplyXdContactAsync(
        ClinicContext context,
        Guid patientId,
        XdContactField field,
        string? expectedAppValue,
        string value,
        XdContactState state,
        CancellationToken ct
    )
    {
        try
        {
            var patient = await OrganizationPatients(context.ClinicId)
                .SingleOrDefaultAsync(x => x.Id == patientId && x.Active && !x.IsAnonymized, ct);
            var current = field == XdContactField.Phone ? patient?.Phone : patient?.Email;
            if (patient is null || !XdContactRules.Same(field, current, expectedAppValue))
                return false;
            patient.ApplyXdContact(field, value);
            await TrackXdContactStates([state], ct);
            Audit(context.ClinicId, context.ActorId, "Patient.ContactFromXd", patientId);
            await db.SaveChangesAsync(ct);
            state.AcceptVersion();
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    public async Task AuditXdContactWriteAsync(
        ClinicContext context,
        Guid patientId,
        XdContactField field,
        CancellationToken ct
    )
    {
        // Which field and whose record; never the value.
        Audit(context.ClinicId, context.ActorId, $"Patient.{field}WrittenToXd", patientId);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }

    private async Task TrackXdContactStates(IReadOnlyCollection<XdContactState> states, CancellationToken ct)
    {
        var ids = states.Select(x => x.Id).ToArray();
        var known = (
            await db
                .XdContactStates.AsNoTracking()
                .Where(x => ids.Contains(x.Id))
                .Select(x => x.Id)
                .ToListAsync(ct)
        ).ToHashSet();
        foreach (var state in states)
            if (known.Contains(state.Id))
            {
                var entry = db.XdContactStates.Attach(state);
                entry.State = EntityState.Modified;
                entry.Property(x => x.Version).OriginalValue = state.ExpectedVersion;
            }
            else
                db.XdContactStates.Add(state);
    }

    public async Task<IReadOnlyList<XdContactIssueView>> XdContactIssuesAsync(
        Guid clinic,
        CancellationToken ct
    ) =>
        await db
            .XdContactStates.AsNoTracking()
            .Where(x => x.ClinicId == clinic && x.Issue != XdContactIssue.None)
            .OrderBy(x => x.ReferenceId)
            .Take(100)
            .Select(x => new XdContactIssueView(
                x.Id,
                x.Reference.PatientId,
                x.Reference.Patient.Name,
                x.Field,
                x.Issue,
                x.Field == XdContactField.Phone ? x.Reference.Patient.Phone : x.Reference.Patient.Email,
                x.IssueXdValue,
                x.Version
            ))
            .ToListAsync(ct);

    public Task ResolveXdContactIssueAsync(
        ClinicContext context,
        Guid id,
        bool useXd,
        CancellationToken ct
    ) => ResolveXdContactIssueAsync(context, id, useXd, null, ct);

    public async Task ResolveXdContactIssueAsync(
        ClinicContext context,
        Guid id,
        bool useXd,
        int? version,
        CancellationToken ct
    )
    {
        var found =
            await db
                .XdContactStates.Where(x => x.Id == id && x.ClinicId == context.ClinicId)
                .Select(x => new { State = x, x.Reference.Patient })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        if (version.HasValue && found.State.Version != version.Value)
            throw new StaleVersionException();
        var value = found.State.IssueXdValue;
        found.State.Resolve(useXd);
        if (useXd)
            found.Patient.ApplyXdContact(found.State.Field, value!);
        Audit(context.ClinicId, context.ActorId, "Patient.XdContactIssueResolved", found.Patient.Id);
        await Save(ct);
    }

    public async Task<PagedResult<PatientView>> PatientsNotInXdAsync(
        Guid clinic,
        Guid connectionId,
        int page,
        int pageSize,
        CancellationToken ct
    )
    {
        var query = OrganizationPatients(clinic)
            .AsNoTracking()
            .Where(p =>
                p.Active
                && !p.IsAnonymized
                && !db.CustomerReferences.Any(r =>
                    r.ClinicId == clinic && r.ConnectionId == connectionId && r.PatientId == p.Id
                )
            );
        return new(
            await query
                .OrderBy(x => x.Name)
                .ThenBy(x => x.Id)
                .Select(ClinicMappers.AsPatientView)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync(ct),
            page,
            pageSize,
            await query.CountAsync(ct)
        );
    }

    public async Task<IReadOnlySet<int>> GetErasedCustomerIdsAsync(
        Guid clinic,
        Guid connectionId,
        CancellationToken ct
    ) =>
        (
            await db
                .ErasedXdCustomers.AsNoTracking()
                .Where(x =>
                    x.ConnectionId == connectionId && OrganizationScope(clinic).Contains(x.OrganizationId)
                )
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
        var clinicOrgs = new Dictionary<Guid, Guid>();
        foreach (var (patient, reference) in items)
        {
            if (!clinicOrgs.TryGetValue(reference.ClinicId, out var orgId))
            {
                orgId = await GetOrganizationIdAsync(reference.ClinicId, ct);
                clinicOrgs[reference.ClinicId] = orgId;
            }
            if (patient.OrganizationId != orgId)
                throw new NotFoundException();
        }
        var lockScopes = items
            .Select(x => (OrgId: clinicOrgs[x.reference.ClinicId], x.reference.ConnectionId))
            .Distinct()
            .OrderBy(x => x.OrgId)
            .ThenBy(x => x.ConnectionId)
            .ToArray();
        foreach (var scope in lockScopes)
            await XdErasureLock.AcquireAsync(db, scope.OrgId, scope.ConnectionId, ct);

        var erased = await LoadErasedCustomerSetAsync(
            items.Select(x =>
                (clinicOrgs[x.reference.ClinicId], x.reference.ConnectionId, x.reference.CustomerId)
            ),
            ct
        );

        var added = 0;
        foreach (var (patient, reference) in items)
        {
            var orgId = clinicOrgs[reference.ClinicId];
            if (erased.Contains((orgId, reference.ConnectionId, reference.CustomerId)))
                continue;
            db.Patients.Add(patient);
            db.CustomerReferences.Add(reference);
            Audit(reference.ClinicId, actor, "Patient.ImportedFromXd", patient.Id);
            added++;
        }
        if (added > 0)
            await Save(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<XdMatchCandidate>> GetXdMatchCandidatesAsync(
        Guid clinic,
        CancellationToken ct
    ) =>
        await OrganizationPatients(clinic)
            .AsNoTracking()
            .Select(p => new XdMatchCandidate(
                p.Id,
                p.TaxNumber,
                p.Phone,
                p.Active,
                db.CustomerReferences.Any(r => r.ClinicId == clinic && r.PatientId == p.Id),
                p.Email
            ))
            .ToListAsync(ct);

    public async Task LinkCustomersAsync(
        IReadOnlyCollection<ExternalCustomerReference> references,
        string actor,
        CancellationToken ct
    )
    {
        if (references.Count == 0)
            return;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var clinicOrgs = new Dictionary<Guid, Guid>();
        foreach (var reference in references)
            if (!clinicOrgs.ContainsKey(reference.ClinicId))
                clinicOrgs[reference.ClinicId] = await GetOrganizationIdAsync(reference.ClinicId, ct);

        var lockScopes = references
            .Select(x => (OrgId: clinicOrgs[x.ClinicId], x.ConnectionId))
            .Distinct()
            .OrderBy(x => x.OrgId)
            .ThenBy(x => x.ConnectionId)
            .ToArray();
        foreach (var scope in lockScopes)
            await XdErasureLock.AcquireAsync(db, scope.OrgId, scope.ConnectionId, ct);

        var erased = await LoadErasedCustomerSetAsync(
            references.Select(x => (clinicOrgs[x.ClinicId], x.ConnectionId, x.CustomerId)),
            ct
        );

        var added = 0;
        foreach (var reference in references)
        {
            var orgId = clinicOrgs[reference.ClinicId];
            if (erased.Contains((orgId, reference.ConnectionId, reference.CustomerId)))
                continue;
            db.CustomerReferences.Add(reference);
            Audit(reference.ClinicId, actor, "Patient.LinkedToXd", reference.PatientId);
            added++;
        }
        if (added > 0)
            await Save(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task LinkCustomerAsync(
        ExternalCustomerReference reference,
        string actor,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var orgId = await GetOrganizationIdAsync(reference.ClinicId, ct);
        await XdErasureLock.AcquireAsync(db, orgId, reference.ConnectionId, ct);
        if (
            await db.ErasedXdCustomers.AnyAsync(
                x =>
                    x.OrganizationId == orgId
                    && x.ConnectionId == reference.ConnectionId
                    && x.CustomerId == reference.CustomerId,
                ct
            )
        )
            throw new ConflictException(ErasedXdCustomerMessage);
        var current = await GetReferenceAsync(reference.ClinicId, reference.PatientId, ct);
        if (current is not null)
        {
            if (
                current.ConnectionId == reference.ConnectionId
                && current.CustomerId == reference.CustomerId
                && current.CustomerKey == reference.CustomerKey
            )
            {
                await transaction.CommitAsync(ct);
                return;
            }
            throw new ConflictException("O cliente já tem uma ligação XD. A substituição exige revisão.");
        }
        db.CustomerReferences.Add(reference);
        Audit(reference.ClinicId, actor, "Patient.LinkedToXd", reference.PatientId);
        await Save(ct);
        await transaction.CommitAsync(ct);
    }

    private async Task<HashSet<(Guid OrgId, Guid ConnectionId, int CustomerId)>> LoadErasedCustomerSetAsync(
        IEnumerable<(Guid OrgId, Guid ConnectionId, int CustomerId)> candidates,
        CancellationToken ct
    )
    {
        var list = candidates.ToList();
        var orgIds = list.Select(x => x.OrgId).Distinct().ToArray();
        var connIds = list.Select(x => x.ConnectionId).Distinct().ToArray();
        var customerIds = list.Select(x => x.CustomerId).Distinct().ToArray();
        var rows = await db
            .ErasedXdCustomers.AsNoTracking()
            .Where(x =>
                orgIds.Contains(x.OrganizationId)
                && connIds.Contains(x.ConnectionId)
                && customerIds.Contains(x.CustomerId)
            )
            .Select(x => new
            {
                x.OrganizationId,
                x.ConnectionId,
                x.CustomerId,
            })
            .ToListAsync(ct);
        return rows.Select(x => (x.OrganizationId, x.ConnectionId, x.CustomerId)).ToHashSet();
    }

    public Task<Service?> GetServiceAsync(Guid clinic, Guid id, CancellationToken ct) =>
        db.Services.AsNoTracking().SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Id == id, ct);

    public Task<Practitioner?> GetPractitionerAsync(Guid clinic, Guid id, CancellationToken ct) =>
        db.Practitioners.AsNoTracking().SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Id == id, ct);

    public async Task<IReadOnlyList<ServiceView>> ListServicesAsync(Guid clinic, CancellationToken ct) =>
        await db
            .Services.AsNoTracking()
            .Where(x => x.ClinicId == clinic)
            .OrderBy(x => x.Name)
            .Select(ClinicMappers.AsServiceView)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<PractitionerView>> ListPractitionersAsync(
        Guid clinic,
        CancellationToken ct
    ) =>
        await (SessionOrganization.HasValue ? TeamPractitioners.Active(db, clinic) : db.Practitioners)
            .AsNoTracking()
            .Where(x =>
                x.ClinicId == clinic
                && (access == null || !access.OwnAgendaOnly || x.Id == access.PractitionerId)
            )
            .OrderBy(x => x.Name)
            .Select(ClinicMappers.AsPractitionerView)
            .ToListAsync(ct);

    public async Task AddServiceAsync(Service service, string actor, CancellationToken ct)
    {
        await using var transaction =
            service.TypeId is not null || service.EquipmentId is not null
                ? await db.Database.BeginTransactionAsync(ct)
                : null;
        await ValidateCatalogTypeAsync(service.ClinicId, service.TypeId, "Service", null, ct);
        await AvailabilityRepository.LockEquipmentAsync(db, service.ClinicId, service.EquipmentId, ct);
        await EnsureActiveEquipmentAsync(service.ClinicId, service.EquipmentId, ct);
        db.Services.Add(service);
        Audit(service.ClinicId, actor, "Service.Created", service.Id);
        await Save(ct);
        if (transaction is not null)
            await transaction.CommitAsync(ct);
    }

    public async Task AddPractitionerAsync(Practitioner practitioner, string actor, CancellationToken ct)
    {
        await using var transaction = practitioner.TypeId is not null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        await ValidateCatalogTypeAsync(practitioner.ClinicId, practitioner.TypeId, "Practitioner", null, ct);
        db.Practitioners.Add(practitioner);
        Audit(practitioner.ClinicId, actor, "Practitioner.Created", practitioner.Id);
        await Save(ct);
        if (transaction is not null)
            await transaction.CommitAsync(ct);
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
        ClinicContext context,
        Guid patientId,
        Guid serviceId,
        Guid practitionerId,
        string key,
        string hash,
        Func<Patient, Service, Practitioner, Appointment> build,
        CancellationToken ct
    )
    {
        if (access?.OwnAgendaOnly == true && practitionerId != access.PractitionerId)
            throw new NotFoundException();
        // An outer use case may atomically consume a waitlist entry with this booking.
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        // Serialize retries of the same intention across API instances. Otherwise concurrent
        // inserts can deadlock between the exclusion constraints and the idempotency index.
        await db.Database.AdvisoryLockAsync($"{context.ClinicId}:{context.ActorId}:{key}", ct);
        var existing = await ReplayAsync(context, key, hash, ct);
        if (existing is not null)
        {
            if (transaction is not null)
                await transaction.CommitAsync(ct);
            return existing;
        }
        // Global lock order: practitioner → service → equipment → staff → patient (→ message-privacy on save).
        await AvailabilityRepository.LockAsync(db, context.ClinicId, practitionerId, ct);
        await AvailabilityRepository.LockServiceAsync(db, context.ClinicId, serviceId, ct);
        var service =
            await db
                .Services.AsNoTracking()
                .SingleOrDefaultAsync(x => x.ClinicId == context.ClinicId && x.Id == serviceId, ct)
            ?? throw new NotFoundException();
        await AvailabilityRepository.LockEquipmentAsync(db, context.ClinicId, service.EquipmentId, ct);
        var staff = await StaffConcurrency.ResolveAndLockAsync(db, context.ClinicId, practitionerId, ct);
        await AvailabilityRepository.LockPatientAsync(db, context.ClinicId, patientId, ct);

        var patient =
            await OrganizationPatients(context.ClinicId)
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == patientId, ct)
            ?? throw new NotFoundException();
        var practitioner =
            await db
                .Practitioners.AsNoTracking()
                .SingleOrDefaultAsync(x => x.ClinicId == context.ClinicId && x.Id == practitionerId, ct)
            ?? throw new NotFoundException();

        var appointment = build(patient, service, practitioner);
        if (staff is not null)
            appointment.AssignStaff(staff.OrganizationId, staff.Id);
        appointment.SetEquipmentCleanup(
            await EquipmentBooking.GetCleanupMinutesAsync(db, context.ClinicId, appointment.EquipmentId, ct)
        );
        // Recheck under locks: team links, practitioner or staff status may have changed concurrently.
        if (
            SessionOrganization.HasValue
            && !await TeamPractitioners
                .Active(db, context.ClinicId)
                .AnyAsync(x => x.Id == appointment.PractitionerId, ct)
        )
            throw new NotFoundException();
        if (
            appointment.PendingApproval
            && !await TeamPractitioners
                .Active(db, context.ClinicId)
                .AnyAsync(x => x.Id == appointment.PractitionerId, ct)
        )
            throw new ConflictException("O profissional já não está disponível para marcação online.");
        if (staff is not null)
        {
            if (!staff.Active)
                throw new ConflictException("O colaborador está inativo.");
            if (!appointment.PendingApproval)
                await StaffConcurrency.EnsureAvailableAsync(db, appointment, staff, ct);
        }
        if (
            !await AvailabilityRepository.IsWithinUsualHoursAsync(
                db,
                context.ClinicId,
                appointment.PractitionerId,
                appointment.StartsAt,
                appointment.EndsAt,
                ct
            )
        )
            Audit(context.ClinicId, context.ActorId, "Appointment.OutsideUsualHours", appointment.Id);
        // One transaction for appointment, request identity and audit. Constraints arbitrate concurrent requests.
        if (!appointment.PendingApproval && CanAuthorizeClinicalAccess)
        {
            appointment.AuthorizeClinicalAccess(initial: true);
            Audit(context.ClinicId, context.ActorId, "Appointment.ClinicalAccessAuthorized", appointment.Id);
        }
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
            if (transaction is null)
                throw new ConflictException(AppointmentConflictMessage(ex));
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var replay = await ReplayAsync(context, key, hash, ct);
            if (replay is not null)
                return replay;
            throw new ConflictException(AppointmentConflictMessage(ex));
        }
        if (transaction is not null)
            await transaction.CommitAsync(ct);
        return new(
            await GetAppointmentAsync(context.ClinicId, appointment.Id, ct) ?? throw new NotFoundException(),
            false
        );
    }

    private IQueryable<AppointmentView> Views(IQueryable<Appointment> appointments) =>
        from appointment in appointments.AsNoTracking()
        where SessionOrganization == null || appointment.OrganizationId == SessionOrganization
        join patient in db.Patients.AsNoTracking()
            on new { appointment.OrganizationId, Id = appointment.PatientId } equals new
            {
                patient.OrganizationId,
                patient.Id,
            }
        join practitioner in db.Practitioners.AsNoTracking()
            on new { appointment.ClinicId, Id = appointment.PractitionerId } equals new
            {
                practitioner.ClinicId,
                practitioner.Id,
            }
        orderby appointment.StartsAt, appointment.Id
        select appointment.ToDto(patient.Name, practitioner.Name);

    public Task<AppointmentView?> GetAppointmentAsync(Guid clinic, Guid id, CancellationToken ct) =>
        Views(
                db.Appointments.Where(x =>
                    x.ClinicId == clinic
                    && x.Id == id
                    && (access == null || !access.OwnAgendaOnly || x.PractitionerId == access.PractitionerId)
                )
            )
            .SingleOrDefaultAsync(ct);

    public async Task<IReadOnlyList<AppointmentView>> ListAppointmentsAsync(
        Guid clinic,
        DateTimeOffset from,
        DateTimeOffset to,
        Guid? patient,
        CancellationToken ct
    )
    {
        var items = await Views(
                db.Appointments.Where(x =>
                        x.ClinicId == clinic
                        && !x.PendingApproval
                        && (
                            access == null
                            || !access.OwnAgendaOnly
                            || x.PractitionerId == access.PractitionerId
                        )
                        && x.StartsAt < to
                        && x.StartsAt > from.AddMinutes(-GabineteFlow.Domain.Rules.MaxDurationMinutes)
                        && x.EndsAt > from
                        && (patient == null || x.PatientId == patient)
                    )
                    .OrderBy(x => x.StartsAt)
                    .ThenBy(x => x.Id)
                    .Take(5001)
            )
            .ToListAsync(ct);
        if (items.Count > 5000)
            throw new DomainException("Demasiadas marcações. Consulte um intervalo mais curto.");
        return items;
    }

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
                .Where(x =>
                    x.ClinicId == context.ClinicId
                    && x.Id == id
                    && (access == null || !access.OwnAgendaOnly || x.PractitionerId == access.PractitionerId)
                )
                .Select(x => new
                {
                    x.PractitionerId,
                    x.PatientId,
                    x.EquipmentId,
                })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        await AvailabilityRepository.LockAsync(db, context.ClinicId, resources.PractitionerId, ct);
        await AvailabilityRepository.LockEquipmentAsync(db, context.ClinicId, resources.EquipmentId, ct);
        var appointment =
            await db.Appointments.SingleOrDefaultAsync(
                x =>
                    x.ClinicId == context.ClinicId
                    && x.Id == id
                    && (access == null || !access.OwnAgendaOnly || x.PractitionerId == access.PractitionerId),
                ct
            ) ?? throw new NotFoundException();
        if (
            action == "Appointment.OnlineApproved"
            && (
                appointment.EffectiveRequestExpiresAt <= clock.GetUtcNow()
                || appointment.OnlineRequestExpiresAt <= clock.GetUtcNow()
            )
        )
            throw new ConflictException(
                "Este pedido expirou. Contacte o cliente para combinar outro horário."
            );
        if (appointment.Version != version)
            throw new StaleVersionException();
        var staff = await StaffConcurrency.ResolveAndLockAsync(db, appointment, ct);
        await AvailabilityRepository.LockPatientAsync(db, context.ClinicId, resources.PatientId, ct);
        // Archiving prevents new bookings and approvals. Existing bookings can still be rescheduled.
        var rescheduling = action == "Appointment.Rescheduled";
        if (
            (action == "Appointment.OnlineApproved" || rescheduling)
            && !await db.Patients.AnyAsync(
                x =>
                    x.OrganizationId == appointment.OrganizationId
                    && x.Id == appointment.PatientId
                    && (x.Active || (rescheduling && x.ArchivedUtc != null))
                    && !x.IsAnonymized,
                ct
            )
        )
            throw new ConflictException("O cliente encontra-se inativo ou anonimizado.");

        if (
            action == "Appointment.OnlineApproved"
            && !await AvailabilityRepository.IsWithinUsualHoursAsync(
                db,
                context.ClinicId,
                appointment.PractitionerId,
                appointment.StartsAt,
                appointment.EndsAt,
                ct
            )
        )
            throw new ConflictException("A disponibilidade mudou. Combine outro horário com o cliente.");
        var cleanupMinutes = action is "Appointment.OnlineApproved" or "Appointment.Rescheduled"
            ? await EquipmentBooking.GetCleanupMinutesAsync(db, context.ClinicId, appointment.EquipmentId, ct)
            : 0;
        if (action == "Appointment.ClinicalAccessAuthorized" && !CanAuthorizeClinicalAccess)
            throw new UnauthorizedAccessException();
        var closingActiveProposal =
            action == "Appointment.Cancelled"
            && appointment.PendingApproval
            && appointment.ProposalStatus == GabineteFlow.Domain.Enums.AppointmentProposalStatus.Proposed;
        if (closingActiveProposal)
        {
            var now = clock.GetUtcNow();
            if (appointment.ProposalExpiresAt <= now || appointment.ProposedStartsAt <= now)
                throw new ConflictException("O prazo desta proposta terminou.");
        }
        update(appointment);
        // Approval and rescheduling both take the machine's current cleanup, not the one at request time.
        if (action is "Appointment.Rescheduled" or "Appointment.OnlineApproved")
            appointment.SetEquipmentCleanup(cleanupMinutes);
        if (action == "Appointment.OnlineApproved" && CanAuthorizeClinicalAccess)
        {
            appointment.AuthorizeClinicalAccess(initial: true);
            Audit(context.ClinicId, context.ActorId, "Appointment.ClinicalAccessAuthorized", appointment.Id);
        }
        if (
            !appointment.PendingApproval
            && (
                action == "Appointment.Rescheduled"
                || appointment.Status
                    is GabineteFlow.Domain.Enums.AppointmentStatus.Scheduled
                        or GabineteFlow.Domain.Enums.AppointmentStatus.Confirmed
            )
        )
        {
            if (staff is not null)
                await StaffConcurrency.EnsureAvailableAsync(db, appointment, staff, ct);
            if (
                action == "Appointment.Rescheduled"
                && !await AvailabilityRepository.IsWithinUsualHoursAsync(
                    db,
                    context.ClinicId,
                    appointment.PractitionerId,
                    appointment.StartsAt,
                    appointment.EndsAt,
                    ct
                )
            )
                Audit(context.ClinicId, context.ActorId, "Appointment.OutsideUsualHours", appointment.Id);
        }
        Audit(context.ClinicId, context.ActorId, action, appointment.Id);
        if (closingActiveProposal)
            Audit(context.ClinicId, context.ActorId, "Appointment.ProposalClosed", appointment.Id);
        await Save(ct);
        if (action == "Appointment.Cancelled" && appointment.PaymentRecorded)
            await RestorePackSessionAsync(context, appointment, ct);
        await transaction.CommitAsync(ct);
        return await GetAppointmentAsync(context.ClinicId, id, ct) ?? throw new NotFoundException();
    }

    private async Task RestorePackSessionAsync(
        ClinicContext context,
        Appointment appointment,
        CancellationToken ct
    )
    {
        // An anonymized patient must not regain active pack balance; cancel proceeds without restore.
        if (
            await db.Patients.AnyAsync(
                x =>
                    x.OrganizationId == appointment.OrganizationId
                    && x.Id == appointment.PatientId
                    && x.IsAnonymized,
                ct
            )
        )
            return;

        // The appointment version has been claimed before touching the pack, as in settlement.
        var ledger = db.SessionPackLedgerEntries.Where(x =>
            x.ClinicId == context.ClinicId
            && x.PatientId == appointment.PatientId
            && x.AppointmentId == appointment.Id
        );
        var packId = await ledger
            .Where(x =>
                x.Kind == SessionPackLedgerKind.Consume
                && !ledger.Any(e => e.Kind == SessionPackLedgerKind.Restore)
            )
            .Select(x => (Guid?)x.PackId)
            .SingleOrDefaultAsync(ct);
        if (packId is null)
            return;

        var pack = db.PatientSessionPacks.Where(x =>
            x.ClinicId == context.ClinicId && x.Id == packId && x.PatientId == appointment.PatientId
        );
        var restored = await pack.Where(x => x.ConsumedSessions > 0 && x.VoidedAtUtc == null)
            .ExecuteUpdateAsync(
                set =>
                    set.SetProperty(x => x.RemainingSessions, x => x.RemainingSessions + 1)
                        .SetProperty(x => x.ConsumedSessions, x => x.ConsumedSessions - 1)
                        .SetProperty(x => x.Version, x => x.Version + 1),
                ct
            );
        if (restored != 1)
            throw new ConflictException(
                "Não foi possível devolver a sessão ao pack. Atualize e tente novamente."
            );

        var balance = await pack.Select(x => x.RemainingSessions).SingleAsync(ct);
        var now = clock.GetUtcNow();
        db.SessionPackLedgerEntries.Add(
            SessionPackLedgerEntry.Restore(
                context.ClinicId,
                packId.Value,
                appointment.PatientId,
                appointment.Id,
                balance,
                context.ActorId,
                now
            )
        );
        db.AuditEntries.Add(
            new(context.ClinicId, context.ActorId, "SessionPack.Restored", packId.Value, now)
        );
        appointment.ClearRecordedPayment();
        await Save(ct);
    }

    public async Task<AppointmentView> ApproveOnlineAppointmentAsync(
        ClinicContext context,
        Guid id,
        int version,
        Guid? existingPatientId,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var resources =
            await db
                .Appointments.AsNoTracking()
                .Where(x =>
                    x.ClinicId == context.ClinicId
                    && x.Id == id
                    && (access == null || !access.OwnAgendaOnly || x.PractitionerId == access.PractitionerId)
                )
                .Select(x => new { x.PractitionerId, x.EquipmentId })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        await AvailabilityRepository.LockAsync(db, context.ClinicId, resources.PractitionerId, ct);
        await AvailabilityRepository.LockEquipmentAsync(db, context.ClinicId, resources.EquipmentId, ct);
        var appointment =
            await db.Appointments.SingleOrDefaultAsync(
                x =>
                    x.ClinicId == context.ClinicId
                    && x.Id == id
                    && (access == null || !access.OwnAgendaOnly || x.PractitionerId == access.PractitionerId),
                ct
            ) ?? throw new NotFoundException();
        if (
            (
                appointment.PendingApproval
                || appointment.Status == GabineteFlow.Domain.Enums.AppointmentStatus.Cancelled
            )
            && (
                appointment.EffectiveRequestExpiresAt <= clock.GetUtcNow()
                || appointment.OnlineRequestExpiresAt <= clock.GetUtcNow()
            )
        )
            throw new ConflictException(
                "Este pedido expirou. Contacte o cliente para combinar outro horário."
            );
        if (appointment.Version != version)
            throw new StaleVersionException();
        if (
            !appointment.PendingApproval
            || appointment.Status != GabineteFlow.Domain.Enums.AppointmentStatus.Scheduled
        )
            throw new DomainException("Esta marcação não é um pedido online por aceitar.");

        var originalPatientId = appointment.PatientId;
        var switchingPatient = existingPatientId is Guid chosen && chosen != originalPatientId;
        var staff = await StaffConcurrency.ResolveAndLockAsync(db, appointment, ct);
        await AvailabilityRepository.LockPatientsAsync(
            db,
            context.ClinicId,
            originalPatientId,
            switchingPatient ? existingPatientId : null,
            ct
        );

        // Re-read the target patient inside the transaction under patient lock to prevent approving for an
        // inactive or concurrently anonymized record.
        var targetPatientId = switchingPatient ? existingPatientId!.Value : originalPatientId;
        var targetPatient =
            await OrganizationPatients(context.ClinicId)
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == targetPatientId, ct)
            ?? throw new NotFoundException();
        if (switchingPatient)
            appointment.UseExistingPatient(targetPatient);
        else if (!targetPatient.Active || targetPatient.IsAnonymized)
            throw new ConflictException("Essa ficha está inativa. Escolha outra.");

        if (
            !await AvailabilityRepository.IsWithinUsualHoursAsync(
                db,
                context.ClinicId,
                appointment.PractitionerId,
                appointment.StartsAt,
                appointment.EndsAt,
                ct
            )
        )
            throw new ConflictException("A disponibilidade mudou. Combine outro horário com o cliente.");
        var cleanupMinutes = await EquipmentBooking.GetCleanupMinutesAsync(
            db,
            context.ClinicId,
            appointment.EquipmentId,
            ct
        );
        appointment.ApproveOnlineRequest();
        appointment.SetEquipmentCleanup(cleanupMinutes);
        if (CanAuthorizeClinicalAccess)
        {
            appointment.AuthorizeClinicalAccess(initial: true);
            Audit(context.ClinicId, context.ActorId, "Appointment.ClinicalAccessAuthorized", appointment.Id);
        }
        if (staff is not null)
            await StaffConcurrency.EnsureAvailableAsync(db, appointment, staff, ct);
        Audit(context.ClinicId, context.ActorId, "Appointment.OnlineApproved", appointment.Id);
        // Flush approval and enforce GiST overlap constraints on the chosen patient before retiring the duplicate.
        await Save(ct);

        if (switchingPatient)
        {
            var duplicate = await db.Patients.SingleOrDefaultAsync(
                x => x.OrganizationId == appointment.OrganizationId && x.Id == originalPatientId,
                ct
            );
            if (
                duplicate is not null
                && duplicate.Active
                && !duplicate.IsAnonymized
                && !await db.Appointments.AnyAsync(
                    x =>
                        x.OrganizationId == appointment.OrganizationId
                        && x.PatientId == originalPatientId
                        && x.Id != appointment.Id
                        && x.Status != GabineteFlow.Domain.Enums.AppointmentStatus.Cancelled,
                    ct
                )
            )
            {
                duplicate.Deactivate();
                Audit(context.ClinicId, context.ActorId, "Patient.OnlineDuplicateRetired", originalPatientId);
                await Save(ct);
            }
        }

        await transaction.CommitAsync(ct);
        return await GetAppointmentAsync(context.ClinicId, id, ct) ?? throw new NotFoundException();
    }

    public async Task<CashMovementView> AddCashMovementAsync(
        ClinicContext context,
        CashMovement movement,
        CancellationToken ct
    ) => (await AddCashMovementWithIdempotencyAsync(context, movement, ct)).Movement;

    public async Task<CreatedCashMovement> AddCashMovementWithIdempotencyAsync(
        ClinicContext context,
        CashMovement movement,
        CancellationToken ct
    )
    {
        await GetOrganizationIdAsync(context.ClinicId, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var timeZoneId =
            await db
                .Clinics.AsNoTracking()
                .Where(c => c.Id == context.ClinicId)
                .Select(c => c.TimeZone)
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        var tz = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        var today = CashRegisterCalculator.LocalDate(movement.CreatedAt, tz);
        await CashDayLock.AcquireAsync(db, context.ClinicId, today, ct);

        if (movement.IdempotencyKey is not null)
        {
            var replay = await TryReplayCashMovementAsync(context.ClinicId, movement, tz, ct);
            if (replay is not null)
            {
                await transaction.CommitAsync(ct);
                return new(replay, true);
            }
        }

        var targetDay = today;
        if (
            await db.CashClosures.AnyAsync(
                x => x.ClinicId == context.ClinicId && x.Date == today && x.ReopenedAt == null,
                ct
            )
        )
        {
            // Today's cash was already counted and closed: record in tomorrow's cash in ascending CashDayLock order.
            targetDay = today.AddDays(1);
            await CashDayLock.AcquireAsync(db, context.ClinicId, targetDay, ct);
            if (
                await db.CashClosures.AnyAsync(
                    x => x.ClinicId == context.ClinicId && x.Date == targetDay && x.ReopenedAt == null,
                    ct
                )
            )
                throw new ConflictException(
                    $"O fecho de caixa de {targetDay.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} já foi feito. Peça a um administrador para o reabrir antes de continuar."
                );
        }
        movement.AssignCashDate(targetDay);

        if (
            movement.Type == GabineteFlow.Domain.Enums.CashMovementType.Float
            && movement.Method == GabineteFlow.Domain.Enums.PaymentMethod.Cash
        )
        {
            var (fromUtc, toUtc) = CashRegisterCalculator.DayWindowUtc(targetDay, tz);
            if (
                await db.CashOpenings.AnyAsync(x => x.ClinicId == context.ClinicId && x.Date == targetDay, ct)
                || await db.CashMovements.AnyAsync(
                    x =>
                        x.ClinicId == context.ClinicId
                        && x.Type == GabineteFlow.Domain.Enums.CashMovementType.Float
                        && x.Method == GabineteFlow.Domain.Enums.PaymentMethod.Cash
                        && (
                            x.CashDate == targetDay
                            || (x.CashDate == null && x.CreatedAt >= fromUtc && x.CreatedAt < toUtc)
                        ),
                    ct
                )
            )
                throw new ConflictException(
                    targetDay == today
                        ? "A caixa de hoje já tem um fundo de maneio registado. Atualize para ver o valor."
                        : $"A caixa de amanhã ({targetDay.ToString("dd/MM", CultureInfo.InvariantCulture)}) já tem um fundo de maneio registado."
                );
        }

        if (movement.AppointmentId is Guid appointmentId)
        {
            var appointment =
                await db
                    .Appointments.AsNoTracking()
                    .SingleOrDefaultAsync(x => x.ClinicId == context.ClinicId && x.Id == appointmentId, ct)
                ?? throw new NotFoundException();
            if (movement.PatientId.HasValue && movement.PatientId != appointment.PatientId)
                throw new DomainException("O cliente do movimento não corresponde à marcação.");
            if (movement.Type == GabineteFlow.Domain.Enums.CashMovementType.Income)
            {
                if (movement.Amount != appointment.ExpectedPrice)
                    throw new DomainException(
                        "Registe o valor integral previsto para a marcação. Pagamentos parciais não são suportados."
                    );
                // Atomic compare-and-set on the appointment PK: competing API instances cannot both claim it.
                // The marker, movement and audit commit together, including when the client closes the receipt.
                var claimed = await db
                    .Appointments.Where(x =>
                        x.ClinicId == context.ClinicId
                        && x.Id == appointmentId
                        && x.Status != GabineteFlow.Domain.Enums.AppointmentStatus.Cancelled
                        && !x.PendingApproval
                        // An approval may move the request to another patient between the read and this claim.
                        && x.PatientId == appointment.PatientId
                        && x.ExpectedPrice == movement.Amount
                        && !x.PaymentRecorded
                        && !db.CashMovements.Any(m =>
                            m.ClinicId == context.ClinicId
                            && m.AppointmentId == appointmentId
                            && m.Type == GabineteFlow.Domain.Enums.CashMovementType.Income
                        )
                    )
                    .ExecuteUpdateAsync(set => set.SetProperty(x => x.PaymentRecorded, true), ct);
                if (claimed != 1)
                {
                    // Paid (also a request paid while pending, before this rule) or cancelled keeps the existing
                    // conflict; the other messages apply only when they are the actual cause.
                    var current = await db
                        .Appointments.AsNoTracking()
                        .Where(x => x.ClinicId == context.ClinicId && x.Id == appointmentId)
                        .Select(x => new
                        {
                            x.PendingApproval,
                            Changed = x.PatientId != appointment.PatientId
                                || x.ExpectedPrice != movement.Amount,
                            Settled = x.Status == GabineteFlow.Domain.Enums.AppointmentStatus.Cancelled
                                || x.PaymentRecorded
                                || db.CashMovements.Any(m =>
                                    m.ClinicId == context.ClinicId
                                    && m.AppointmentId == appointmentId
                                    && m.Type == GabineteFlow.Domain.Enums.CashMovementType.Income
                                ),
                        })
                        .SingleOrDefaultAsync(ct);
                    if (current is { Settled: false, PendingApproval: true })
                        throw new DomainException("Aceite primeiro o pedido online.");
                    if (current is { Settled: false, Changed: true })
                        throw new ConflictException(
                            "A marcação foi alterada entretanto. Atualize antes de registar o pagamento."
                        );
                    throw new ConflictException(
                        "Esta marcação já tem um pagamento registado. Atualize para consultar ou reimprimir o talão."
                    );
                }
            }
        }
        db.CashMovements.Add(movement);
        Audit(context.ClinicId, context.ActorId, "CashMovement.Created", movement.Id);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex)
            when (ex.InnerException
                    is PostgresException { ConstraintName: "IX_CashMovements_ClinicId_IdempotencyKey" }
            )
        {
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var winner =
                await TryReplayCashMovementAsync(context.ClinicId, movement, tz, ct)
                ?? throw new ConflictException("Idempotency-Key já usada com dados diferentes.");
            return new(winner, true);
        }

        return new(await ToCashMovementViewAsync(context.ClinicId, movement, tz, ct), false);
    }

    private async Task<CashMovementView?> TryReplayCashMovementAsync(
        Guid clinic,
        CashMovement requested,
        TimeZoneInfo tz,
        CancellationToken ct
    )
    {
        if (requested.IdempotencyKey is null)
            return null;
        var existing = await db
            .CashMovements.AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.ClinicId == clinic && x.IdempotencyKey == requested.IdempotencyKey,
                ct
            );
        if (existing is null)
            return null;
        var same =
            existing.Type == requested.Type
            && existing.Method == requested.Method
            && existing.Amount == requested.Amount
            && existing.Description == requested.Description
            && existing.AppointmentId == requested.AppointmentId
            && existing.PatientId == requested.PatientId;
        if (!same)
            throw new ConflictException("Idempotency-Key já usada com dados diferentes.");
        return await ToCashMovementViewAsync(clinic, existing, tz, ct);
    }

    private async Task<CashMovementView> ToCashMovementViewAsync(
        Guid clinic,
        CashMovement movement,
        TimeZoneInfo tz,
        CancellationToken ct
    )
    {
        string? patientName = null;
        if (movement.PatientId.HasValue)
        {
            patientName = await OrganizationPatients(clinic)
                .AsNoTracking()
                .Where(x => x.Id == movement.PatientId.Value)
                .Select(x => x.Name)
                .SingleOrDefaultAsync(ct);
        }
        var cashDate = movement.CashDate ?? CashRegisterCalculator.LocalDate(movement.CreatedAt, tz);
        var notice = CashRegisterCalculator.NextCashDayNotice(
            cashDate,
            movement.CreatedAt,
            tz,
            movement.AppointmentId.HasValue
        );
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
            movement.CreatedBy,
            movement.SaleId,
            cashDate,
            notice
        );
    }

    public async Task<CashMovementView?> GetAppointmentPaymentAsync(
        Guid clinic,
        Guid appointment,
        CancellationToken ct
    )
    {
        var movement = await db
            .CashMovements.AsNoTracking()
            .Where(x =>
                x.ClinicId == clinic
                && x.AppointmentId == appointment
                && x.Type == GabineteFlow.Domain.Enums.CashMovementType.Income
            )
            .OrderBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .FirstOrDefaultAsync(ct);
        if (movement is null)
            return null;
        var timeZoneId = await db
            .Clinics.AsNoTracking()
            .Where(c => c.Id == clinic)
            .Select(c => c.TimeZone)
            .SingleOrDefaultAsync(ct);
        var tz = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId ?? "Europe/Lisbon");
        var cashDate = movement.CashDate ?? CashRegisterCalculator.LocalDate(movement.CreatedAt, tz);
        var notice = CashRegisterCalculator.NextCashDayNotice(
            cashDate,
            movement.CreatedAt,
            tz,
            isAppointmentPayment: true
        );
        var patientName = await (
            from booking in db.Appointments.AsNoTracking()
            where booking.ClinicId == clinic && booking.Id == appointment
            join patient in db.Patients.AsNoTracking()
                on new { booking.OrganizationId, Id = booking.PatientId } equals new
                {
                    patient.OrganizationId,
                    patient.Id,
                }
            select patient.Name
        ).SingleAsync(ct);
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
            movement.CreatedBy,
            movement.SaleId,
            cashDate,
            notice
        );
    }

    public async Task<IReadOnlyList<CashMovementView>> ListCashMovementsAsync(
        Guid clinic,
        DateOnly date,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct
    )
    {
        var timeZoneId = await db
            .Clinics.AsNoTracking()
            .Where(c => c.Id == clinic)
            .Select(c => c.TimeZone)
            .SingleOrDefaultAsync(ct);
        var tz = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId ?? "Europe/Lisbon");
        var rows = await (
            from m in db.CashMovements.AsNoTracking()
            where
                m.ClinicId == clinic
                && (m.CashDate == date || (m.CashDate == null && m.CreatedAt >= @from && m.CreatedAt < to))
                && (
                    SessionOrganization == null
                    || EF.Property<Guid>(m, "OrganizationId") == SessionOrganization
                )
            orderby m.CreatedAt descending, m.Id descending
            join p in db.Patients.AsNoTracking()
                on new
                {
                    OrganizationId = EF.Property<Guid>(m, "OrganizationId"),
                    Id = m.PatientId,
                } equals new { p.OrganizationId, Id = (Guid?)p.Id }
                into pGroup
            from patient in pGroup.DefaultIfEmpty()
            select new
            {
                m.Id,
                m.AppointmentId,
                m.PatientId,
                PatientName = patient != null ? patient.Name : null,
                m.Type,
                m.Method,
                m.Amount,
                m.Description,
                m.CreatedAt,
                m.CreatedBy,
                m.SaleId,
                m.CashDate,
            }
        ).ToListAsync(ct);
        return rows.Select(m =>
            {
                var cashDate = m.CashDate ?? date;
                var notice = CashRegisterCalculator.NextCashDayNotice(
                    cashDate,
                    m.CreatedAt,
                    tz,
                    m.AppointmentId.HasValue
                );
                return new CashMovementView(
                    m.Id,
                    m.AppointmentId,
                    m.PatientId,
                    m.PatientName,
                    m.Type,
                    m.Method,
                    m.Amount,
                    m.Description,
                    m.CreatedAt,
                    m.CreatedBy,
                    m.SaleId,
                    cashDate,
                    notice
                );
            })
            .ToList();
    }

    public Task<ClinicalRecord?> GetClinicalRecordAsync(Guid clinic, Guid id, CancellationToken ct) =>
        db
            .ClinicalRecords.AsNoTracking()
            .SingleOrDefaultAsync(
                x =>
                    x.ClinicId == clinic
                    && x.Id == id
                    && OrganizationScope(clinic).Contains(EF.Property<Guid>(x, "OrganizationId")),
                ct
            );

    public async Task<IReadOnlyList<ClinicalRecordView>> ListClinicalRecordsByPatientAsync(
        Guid clinic,
        Guid patientId,
        bool includeConfidential,
        CancellationToken ct
    )
    {
        if (await GetPatientAsync(clinic, patientId, ct) is null)
            throw new NotFoundException();
        var allowed = await AuthorizedHistoryClinicsAsync(clinic, ct, clinical: true);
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
        var allowed = await AuthorizedHistoryClinicsAsync(clinic, ct, clinical: true);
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
        Audit(record.ClinicId, actor, "ClinicalRecord.Created", record.Id);
        await Save(ct);
        return record;
    }

    private Task<ClinicalRecordSubmission?> FindClinicalRecordSubmissionAsync(
        ClinicContext context,
        string keyHash,
        CancellationToken ct
    ) =>
        db
            .ClinicalRecordSubmissions.AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.ClinicId == context.ClinicId && x.ActorId == context.ActorId && x.KeyHash == keyHash,
                ct
            );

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
                throw new ConflictException(ClinicalRecordIdempotencyConflictMessage);
            var replay =
                await GetClinicalRecordAsync(context.ClinicId, existing.ClinicalRecordId, ct)
                ?? throw new NotFoundException();
            if (transaction is not null)
                await transaction.CommitAsync(ct);
            return replay;
        }

        var created = await create();
        db.ClinicalRecordSubmissions.Add(
            new(context.ClinicId, context.ActorId, keyHash, requestHash, created.Id, clock.GetUtcNow())
        );
        db.ClinicalRecords.Add(created);
        Audit(created.ClinicId, context.ActorId, "ClinicalRecord.Created", created.Id);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsClinicalRecordSubmissionConflict(ex))
        {
            if (transaction is null)
                throw new ConflictException(ClinicalRecordIdempotencyConflictMessage);
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var raced = await FindClinicalRecordSubmissionAsync(context, keyHash, ct);
            if (raced is not null && raced.RequestHash == requestHash)
            {
                return await GetClinicalRecordAsync(context.ClinicId, raced.ClinicalRecordId, ct)
                    ?? throw new NotFoundException();
            }
            throw new ConflictException(ClinicalRecordIdempotencyConflictMessage);
        }

        var record =
            await GetClinicalRecordAsync(context.ClinicId, created.Id, ct) ?? throw new NotFoundException();
        if (transaction is not null)
            await transaction.CommitAsync(ct);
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
            throw new StaleVersionException();
        if (request.BirthDateSpecified)
        {
            if (await HasXdReferenceAsync(entity.OrganizationId, entity.Id, ct))
                throw new DomainException(
                    "A data de nascimento é fornecida pelo XD e não pode ser editada nesta ficha."
                );
            entity.ChangeBirthDate(request.BirthDate, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
        }
        entity.Update(request.Name, request.Email, request.Phone, request.TaxNumber);
        Audit(context.ClinicId, context.ActorId, "Patient.Updated", id);
        await Save(ct);
        return entity;
    }

    public async Task<Patient> SetPatientActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Serialize archive with new bookings and anonymization across clinics.
        await AvailabilityRepository.LockPatientAsync(db, context.ClinicId, id, ct);
        var entity =
            await OrganizationPatients(context.ClinicId).SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new NotFoundException();
        if (entity.Version != request.Version)
            throw new StaleVersionException();
        var changed = request.Active ? entity.Reactivate() : entity.Archive(clock.GetUtcNow());
        if (changed)
        {
            Audit(
                context.ClinicId,
                context.ActorId,
                request.Active ? "Patient.Reactivated" : "Patient.Archived",
                id
            );
            await Save(ct);
        }
        await transaction.CommitAsync(ct);
        return entity;
    }

    public async Task<Service> UpdateServiceAsync(
        ClinicContext context,
        Guid id,
        UpdateService request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (request.TypeId is Guid typeId)
            await LockCatalogTypeAsync(context.ClinicId, typeId, ct);
        await AvailabilityRepository.LockServiceAsync(db, context.ClinicId, id, ct);
        var entity =
            await db.Services.SingleOrDefaultAsync(x => x.ClinicId == context.ClinicId && x.Id == id, ct)
            ?? throw new NotFoundException();
        if (entity.Version != request.Version)
            throw new StaleVersionException();
        await ValidateCatalogTypeAsync(
            context.ClinicId,
            request.TypeId,
            "Service",
            entity.TypeId,
            ct,
            alreadyLocked: true
        );
        var equipment = request.EquipmentIdSpecified ? request.EquipmentId : entity.EquipmentId;
        // Keeping a machine that was later deactivated is allowed; choosing a new one requires it active.
        if (equipment != entity.EquipmentId)
        {
            await AvailabilityRepository.LockEquipmentAsync(db, context.ClinicId, equipment, ct);
            await EnsureActiveEquipmentAsync(context.ClinicId, equipment, ct);
        }
        var description = request.DescriptionSpecified ? request.Description : entity.Description;
        entity.Update(
            request.Name,
            request.DurationMinutes,
            request.Price,
            request.TypeId,
            equipment,
            description,
            request.OccupiesPractitioner
        );
        Audit(context.ClinicId, context.ActorId, "Service.Updated", id);
        await Save(ct);
        await transaction.CommitAsync(ct);
        return entity;
    }

    public async Task<Service> SetServiceActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AvailabilityRepository.LockServiceAsync(db, context.ClinicId, id, ct);
        var entity =
            await db.Services.SingleOrDefaultAsync(x => x.ClinicId == context.ClinicId && x.Id == id, ct)
            ?? throw new NotFoundException();
        if (entity.Version != request.Version)
            throw new StaleVersionException();
        if (request.Active)
        {
            // A service cannot come back bookable while its machine is out of service.
            await AvailabilityRepository.LockEquipmentAsync(db, context.ClinicId, entity.EquipmentId, ct);
            await EnsureActiveEquipmentAsync(context.ClinicId, entity.EquipmentId, ct);
            entity.Activate();
        }
        else
            entity.Deactivate();
        Audit(
            context.ClinicId,
            context.ActorId,
            request.Active ? "Service.Activated" : "Service.Deactivated",
            id
        );
        await Save(ct);
        await transaction.CommitAsync(ct);
        return entity;
    }

    public async Task<Practitioner> UpdatePractitionerAsync(
        ClinicContext context,
        Guid id,
        UpdatePractitioner request,
        CancellationToken ct
    )
    {
        await using var transaction = request.TypeId is not null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        var entity =
            await db.Practitioners.SingleOrDefaultAsync(x => x.ClinicId == context.ClinicId && x.Id == id, ct)
            ?? throw new NotFoundException();
        if (entity.Version != request.Version)
            throw new StaleVersionException();
        await ValidateCatalogTypeAsync(context.ClinicId, request.TypeId, "Practitioner", entity.TypeId, ct);
        var teamName = await (
            from link in db.PractitionerStaffLinks
            join member in db.StaffMembers
                on new { link.OrganizationId, Id = link.StaffMemberId } equals new
                {
                    member.OrganizationId,
                    member.Id,
                }
            where link.ClinicId == context.ClinicId && link.PractitionerId == id
            select member.Name
        ).SingleOrDefaultAsync(ct);
        if (teamName is not null && request.Name.Trim() != teamName)
            throw new DomainException(
                "Altere o nome em Funcionários para atualizar todos os gabinetes da pessoa."
            );
        entity.Update(request.Name, request.TypeId);
        Audit(context.ClinicId, context.ActorId, "Practitioner.Updated", id);
        await Save(ct);
        if (transaction is not null)
            await transaction.CommitAsync(ct);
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
            throw new StaleVersionException();
        entity.Update(request.Name, request.DescriptionSpecified ? request.Description : entity.Description);
        Audit(context.ClinicId, context.ActorId, "CatalogType.Updated", id);
        await Save(ct);
        return entity;
    }

    public async Task<CatalogType> SetCatalogTypeActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockCatalogTypeAsync(context.ClinicId, id, ct);
        var entity =
            await db.CatalogTypes.SingleOrDefaultAsync(x => x.ClinicId == context.ClinicId && x.Id == id, ct)
            ?? throw new NotFoundException();
        if (entity.Version != request.Version)
            throw new StaleVersionException();
        entity.SetActive(request.Active);
        Audit(
            context.ClinicId,
            context.ActorId,
            request.Active ? "CatalogType.Restored" : "CatalogType.Archived",
            id
        );
        await Save(ct);
        await transaction.CommitAsync(ct);
        return entity;
    }

    public async Task<IReadOnlyList<CatalogTypeView>> ListCatalogTypesAsync(
        Guid clinic,
        CancellationToken ct
    ) =>
        await db
            .CatalogTypes.AsNoTracking()
            .Where(x => x.ClinicId == clinic)
            .OrderBy(x => x.Kind)
            .ThenBy(x => x.Name)
            .Select(x => new CatalogTypeView(x.Id, x.Kind, x.Name, x.Version, x.Active, x.Description))
            .ToListAsync(ct);

    private Task LockCatalogTypeAsync(Guid clinic, Guid id, CancellationToken ct) =>
        db.Database.AdvisoryLockAsync($"catalog-type:{clinic}:{id}", ct);

    private async Task ValidateCatalogTypeAsync(
        Guid clinic,
        Guid? typeId,
        string kind,
        Guid? currentTypeId,
        CancellationToken ct,
        bool alreadyLocked = false
    )
    {
        if (typeId is not Guid id)
            return;
        if (!alreadyLocked)
            await LockCatalogTypeAsync(clinic, id, ct);
        var type = await db
            .CatalogTypes.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Id == id && x.Kind == kind, ct);
        if (type is null)
            throw new DomainException("O tipo selecionado não pertence a este catálogo do gabinete.");
        if (!type.Active && typeId != currentTypeId)
            throw new DomainException("O tipo selecionado está arquivado. Escolha outro tipo.");
    }

    public async Task AddCatalogTypeAsync(CatalogType type, string actor, CancellationToken ct)
    {
        db.CatalogTypes.Add(type);
        Audit(type.ClinicId, actor, "CatalogType.Created", type.Id);
        await Save(ct);
    }

    public async Task<PagedResult<PatientAppointmentHistoryItem>> PatientAppointmentHistoryAsync(
        Guid clinic,
        Guid patient,
        int page,
        int pageSize,
        CancellationToken ct
    )
    {
        if (access?.OwnAgendaOnly == true)
            throw new UnauthorizedAccessException();
        if (await GetPatientAsync(clinic, patient, ct) is null)
            throw new NotFoundException();
        var allowed = await AuthorizedHistoryClinicsAsync(clinic, ct);

        var baseQuery = db
            .Appointments.AsNoTracking()
            .Where(x =>
                x.PatientId == patient
                && allowed.Contains(x.ClinicId)
                && (SessionOrganization == null || x.OrganizationId == SessionOrganization)
            );

        var count = await baseQuery.CountAsync(ct);
        if (count == 0)
            return new([], 1, pageSize, 0);

        var lastPage = Math.Max(1, (int)Math.Ceiling(count / (double)pageSize));
        page = Math.Clamp(page, 1, lastPage);

        var pagedAppointments = await (
            from a in baseQuery
                .OrderByDescending(x => x.StartsAt)
                .ThenBy(x => x.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
            join c in db.Clinics.AsNoTracking() on a.ClinicId equals c.Id
            join p in db.Patients.AsNoTracking()
                on new { a.OrganizationId, Id = a.PatientId } equals new { p.OrganizationId, p.Id }
            join pr in db.Practitioners.AsNoTracking()
                on new { a.ClinicId, Id = a.PractitionerId } equals new { pr.ClinicId, pr.Id }
            select new PatientAppointmentHistoryItem(a.ClinicId, c.Name, a.ToDto(p.Name, pr.Name))
        ).ToListAsync(ct);

        return new(pagedAppointments, page, pageSize, count);
    }

    public async Task<ActivityReport> GetActivityReportAsync(
        Guid clinic,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct
    )
    {
        // Both breakdowns and the totals describe one database snapshot; no agenda row limit applies.
        await using var transaction = await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.RepeatableRead,
            ct
        );
        var appointments = db
            .Appointments.AsNoTracking()
            .Where(x =>
                x.ClinicId == clinic
                && !x.PendingApproval
                && (SessionOrganization == null || x.OrganizationId == SessionOrganization)
                && (access == null || !access.OwnAgendaOnly || x.PractitionerId == access.PractitionerId)
                && x.StartsAt < to
                && x.EndsAt > from
                && x.StartsAt > from.AddMinutes(-GabineteFlow.Domain.Rules.MaxDurationMinutes)
            );
        var byPractitioner = await (
            from a in appointments
            join p in db.Practitioners.AsNoTracking()
                on new { a.ClinicId, Id = a.PractitionerId } equals new { p.ClinicId, p.Id }
            group a by new { a.PractitionerId, p.Name } into g
            select new PractitionerActivity(
                g.Key.PractitionerId,
                g.Key.Name,
                g.Count(),
                g.Count(a => a.Status == GabineteFlow.Domain.Enums.AppointmentStatus.Completed),
                g.Count(a => a.Status == GabineteFlow.Domain.Enums.AppointmentStatus.Cancelled),
                g.Count(a => a.Status == GabineteFlow.Domain.Enums.AppointmentStatus.NoShow),
                g.Sum(a =>
                    a.Status == GabineteFlow.Domain.Enums.AppointmentStatus.Completed ? a.ExpectedPrice : 0m
                ),
                g.Sum(a =>
                    a.Status != GabineteFlow.Domain.Enums.AppointmentStatus.Cancelled ? a.ExpectedPrice : 0m
                )
            )
        ).ToListAsync(ct);
        var byService = await appointments
            .GroupBy(a => new { a.ServiceId, a.ServiceName })
            .Select(g => new ServiceActivity(
                g.Key.ServiceId,
                g.Key.ServiceName,
                g.Count(),
                g.Count(a => a.Status == GabineteFlow.Domain.Enums.AppointmentStatus.Completed),
                g.Sum(a =>
                    a.Status == GabineteFlow.Domain.Enums.AppointmentStatus.Completed ? a.ExpectedPrice : 0m
                ),
                g.Sum(a =>
                    a.Status != GabineteFlow.Domain.Enums.AppointmentStatus.Cancelled ? a.ExpectedPrice : 0m
                )
            ))
            .ToListAsync(ct);
        await transaction.CommitAsync(ct);
        var total = byPractitioner.Sum(x => x.TotalAppointments);
        var completed = byPractitioner.Sum(x => x.CompletedAppointments);
        return new(
            from.ToString("O"),
            to.ToString("O"),
            total,
            completed,
            byPractitioner.Sum(x => x.CancelledAppointments),
            byPractitioner.Sum(x => x.NoShowAppointments),
            byPractitioner.Sum(x => x.ExpectedRevenue),
            byPractitioner.Sum(x => x.CompletedRevenue),
            total == 0 ? 0 : Math.Round(100.0 * completed / total, 1),
            byPractitioner.OrderByDescending(x => x.CompletedRevenue).ThenBy(x => x.PractitionerId).ToList(),
            byService.OrderByDescending(x => x.CompletedRevenue).ThenBy(x => x.ServiceId).ToList()
        );
    }

    public async Task<DailySummarySnapshot> GetDailySummarySnapshotAsync(
        Guid clinic,
        DateOnly date,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct
    )
    {
        // Movements, sales, appointments and the pack ledger describe one database snapshot.
        await using var transaction = await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.RepeatableRead,
            ct
        );
        // Only movements that feed CashRegisterSummary.TotalIncome: incomes and sale refunds.
        var movements = await (
            from m in db.CashMovements.AsNoTracking()
            where
                m.ClinicId == clinic
                && (m.CashDate == date || (m.CashDate == null && m.CreatedAt >= @from && m.CreatedAt < to))
                && (
                    SessionOrganization == null
                    || EF.Property<Guid>(m, "OrganizationId") == SessionOrganization
                )
                && (
                    m.Type == GabineteFlow.Domain.Enums.CashMovementType.Income
                    || (m.Type == GabineteFlow.Domain.Enums.CashMovementType.Expense && m.SaleId != null)
                )
            orderby m.CreatedAt, m.Id
            join p in db.Patients.AsNoTracking()
                on new
                {
                    OrganizationId = EF.Property<Guid>(m, "OrganizationId"),
                    Id = m.PatientId,
                } equals new { p.OrganizationId, Id = (Guid?)p.Id }
                into pGroup
            from patient in pGroup.DefaultIfEmpty()
            select new DailySummaryMovementRow(
                m.Id,
                m.AppointmentId,
                m.PatientId,
                patient != null ? patient.Name : null,
                m.SaleId,
                m.Type,
                m.Amount,
                m.Description,
                m.CreatedAt
            )
        ).ToListAsync(ct);

        var saleIds = movements
            .Where(m => m.SaleId is not null)
            .Select(m => m.SaleId!.Value)
            .Distinct()
            .ToList();
        var sales = new List<DailySummarySale>();
        if (saleIds.Count > 0)
        {
            var packLines = await db
                .PatientSessionPacks.AsNoTracking()
                .Where(x => x.ClinicId == clinic && saleIds.Contains(x.SaleId))
                .Select(x => new { x.SaleId, x.SaleLineId })
                .ToListAsync(ct);
            var packLineKeys = packLines.Select(x => (x.SaleId, x.SaleLineId)).ToHashSet();
            var rows = await db
                .Sales.AsNoTracking()
                .Where(s => s.ClinicId == clinic && saleIds.Contains(s.Id))
                .Select(s => new
                {
                    s.Id,
                    Lines = s
                        .Lines.OrderBy(l => l.Name)
                        .Select(l => new
                        {
                            l.Id,
                            l.Name,
                            l.Quantity,
                            l.LineTotal,
                        })
                        .ToList(),
                })
                .AsSplitQuery()
                .ToListAsync(ct);
            sales.AddRange(
                rows.Select(s => new DailySummarySale(
                    s.Id,
                    s.Lines.Select(l => new DailySummarySaleLine(
                            l.Id,
                            l.Name,
                            l.Quantity,
                            l.LineTotal,
                            packLineKeys.Contains((s.Id, l.Id))
                        ))
                        .ToList()
                ))
            );
        }

        var appointmentIds = movements
            .Where(m => m.Type == GabineteFlow.Domain.Enums.CashMovementType.Income)
            .Select(m => m.AppointmentId)
            .OfType<Guid>()
            .Distinct()
            .ToList();
        var appointments =
            appointmentIds.Count == 0
                ? new List<DailySummaryAppointment>()
                : await (
                    from a in db.Appointments.AsNoTracking()
                    where a.ClinicId == clinic && appointmentIds.Contains(a.Id)
                    join p in db.Patients.AsNoTracking()
                        on new { OrganizationId = a.OrganizationId, Id = a.PatientId } equals new
                        {
                            p.OrganizationId,
                            Id = p.Id,
                        }
                        into pGroup
                    from patient in pGroup.DefaultIfEmpty()
                    select new DailySummaryAppointment(
                        a.Id,
                        a.ServiceName,
                        a.PatientId,
                        patient != null ? patient.Name : null
                    )
                ).ToListAsync(ct);

        var netPackSessions = await db
            .SessionPackLedgerEntries.AsNoTracking()
            .Where(x =>
                x.ClinicId == clinic
                && x.AppointmentId != null
                && x.OccurredAtUtc >= from
                && x.OccurredAtUtc < to
                && (x.Kind == SessionPackLedgerKind.Consume || x.Kind == SessionPackLedgerKind.Restore)
                && (
                    SessionOrganization == null
                    || EF.Property<Guid>(x, "OrganizationId") == SessionOrganization
                )
            )
            .SumAsync(x => -x.Delta, ct);

        await transaction.CommitAsync(ct);
        return new DailySummarySnapshot(movements, sales, appointments, netPackSessions);
    }

    public Task<CashClosure?> GetOpenCashClosureAsync(Guid clinic, DateOnly date, CancellationToken ct) =>
        db
            .CashClosures.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Date == date && x.ReopenedAt == null, ct);

    public async Task AddCashClosureAsync(
        CashClosure closure,
        string actor,
        string alreadyClosed,
        CancellationToken ct
    )
    {
        var timeZoneId =
            await db
                .Clinics.AsNoTracking()
                .Where(c => c.Id == closure.ClinicId)
                .Select(c => c.TimeZone)
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        CashRegisterCalculator.RejectFutureClosureDate(
            closure.Date,
            closure.ClosedAt,
            TimeZoneInfo.FindSystemTimeZoneById(timeZoneId)
        );
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await CashDayLock.AcquireAsync(db, closure.ClinicId, closure.Date, ct);
        db.CashClosures.Add(closure);
        Audit(closure.ClinicId, actor, "CashClosure.Created", closure.Id);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { ConstraintName: "IX_CashClosures_OpenPerDay" })
        {
            throw new ConflictException(alreadyClosed);
        }
    }

    public async Task<(CashClosure Closure, CashRegisterSummary Summary)> CloseCashDayAsync(
        ClinicContext context,
        BlindCashCloseRequest request,
        DateTimeOffset closedAt,
        string alreadyClosed,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var timeZoneId =
            await db
                .Clinics.AsNoTracking()
                .Where(c => c.Id == context.ClinicId)
                .Select(c => c.TimeZone)
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        var tz = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        var closureDate = CashRegisterCalculator.ParseOrToday(request.Date, closedAt, tz);
        CashRegisterCalculator.RejectFutureClosureDate(closureDate, closedAt, tz);
        await CashDayLock.AcquireAsync(db, context.ClinicId, closureDate, ct);
        if (
            await db.CashClosures.AnyAsync(
                x => x.ClinicId == context.ClinicId && x.Date == closureDate && x.ReopenedAt == null,
                ct
            )
        )
            throw new ConflictException(alreadyClosed);

        var (fromUtc, toUtc) = CashRegisterCalculator.DayWindowUtc(closureDate, tz);
        var movements = await ListCashMovementsAsync(context.ClinicId, closureDate, fromUtc, toUtc, ct);
        var summary = CashRegisterCalculator.Summarize(closureDate, movements);
        var closedBy = string.IsNullOrWhiteSpace(context.ActorId) ? "Receção" : context.ActorId;
        var closure = CashRegisterCalculator.BuildClosure(
            context.ClinicId,
            closureDate,
            closedBy,
            closedAt,
            request,
            summary
        );
        db.CashClosures.Add(closure);
        Audit(context.ClinicId, context.ActorId, "CashClosure.Created", closure.Id);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { ConstraintName: "IX_CashClosures_OpenPerDay" })
        {
            throw new ConflictException(alreadyClosed);
        }
        return (closure, summary);
    }

    public async Task ReopenCashClosureAsync(
        ClinicContext context,
        DateOnly date,
        string reason,
        DateTimeOffset at,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await CashDayLock.AcquireAsync(db, context.ClinicId, date, ct);
        var closure =
            await db.CashClosures.SingleOrDefaultAsync(
                x => x.ClinicId == context.ClinicId && x.Date == date && x.ReopenedAt == null,
                ct
            ) ?? throw new NotFoundException();
        closure.Reopen(context.ActorId, reason, at);
        Audit(context.ClinicId, context.ActorId, "CashClosure.Reopened", closure.Id);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Este fecho de caixa já foi reaberto.");
        }
    }

    private void Audit(Guid clinic, string actor, string action, Guid resource) =>
        db.AuditEntries.Add(new(clinic, actor, action, resource, clock.GetUtcNow()));

    private async Task EnsureActiveEquipmentAsync(Guid clinic, Guid? equipment, CancellationToken ct)
    {
        if (
            equipment.HasValue
            && !await db.Equipment.AnyAsync(x => x.ClinicId == clinic && x.Id == equipment && x.Active, ct)
        )
            throw new DomainException("A máquina selecionada não existe neste gabinete ou está desativada.");
    }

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
        catch (DbUpdateException ex)
            when (ex.InnerException
                    is PostgresException
                    {
                        SqlState: "23514",
                        ConstraintName: "customer_reference_not_erased"
                    }
            )
        {
            throw new ConflictException(ErasedXdCustomerMessage);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" })
        {
            throw new ConflictException(UniqueConstraintMessage(ex));
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23P01" })
        {
            throw new ConflictException(AppointmentConflictMessage(ex));
        }
    }

    internal const string ClinicalRecordIdempotencyConflictMessage =
        "Idempotency-Key já usada com dados diferentes.";

    internal static bool IsClinicalRecordSubmissionConflict(DbUpdateException exception) =>
        exception.InnerException
            is PostgresException { SqlState: "23505", ConstraintName: "PK_ClinicalRecordSubmissions" };

    internal static string UniqueConstraintMessage(DbUpdateException exception) =>
        IsClinicalRecordSubmissionConflict(exception)
            ? ClinicalRecordIdempotencyConflictMessage
            : "Já existe uma associação para esta ficha ou cliente XD.";

    private static string AppointmentConflictMessage(DbUpdateException exception) =>
        (exception.InnerException as PostgresException)?.ConstraintName switch
        {
            "appointment_patient_overlap" =>
                "Este cliente já tem outra marcação neste horário na organização.",
            "appointment_practitioner_overlap" or "appointment_staff_overlap" =>
                "Este funcionário já tem outra marcação neste horário.",
            "appointment_equipment_overlap" => "A máquina deste serviço já está ocupada neste horário.",
            _ =>
                "Não foi possível guardar a marcação devido a um conflito. Atualize a agenda antes de tentar novamente.",
        };
}
