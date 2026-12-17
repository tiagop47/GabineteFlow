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

public sealed class XdCustomerLinkRepository(
    ApplicationDbContext db,
    TimeProvider clock,
    IHttpContextAccessor? http = null
) : IXdCustomerLinkRepository
{
    internal const string ErasedXdCustomerMessage =
        "Os dados deste cliente XD foram anonimizados a pedido do titular e não podem ser importados.";

    private ClinicOrganizationScope? scope;

    private ClinicOrganizationScope Scope => scope ??= new(db, http);

    private IQueryable<Guid> OrganizationScope(Guid clinic) => Scope.Organizations(clinic);

    private IQueryable<Patient> OrganizationPatients(Guid clinic) => Scope.Patients(clinic);

    private Task<Guid> GetOrganizationIdAsync(Guid clinic, CancellationToken ct) =>
        Scope.RequireOrganizationIdAsync(clinic, ct);

    private void Audit(Guid clinic, string actor, string action, Guid resource) =>
        db.AuditEntries.Add(new(clinic, actor, action, resource, clock.GetUtcNow()));

    private Task Save(CancellationToken ct) => ClinicRepository.SaveAsync(db, ct);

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

        var existing = await LoadExistingReferenceKeysAsync(
            items.Select(x => (x.reference.ClinicId, x.reference.ConnectionId)),
            ct
        );

        var added = 0;
        foreach (var (patient, reference) in items)
        {
            var orgId = clinicOrgs[reference.ClinicId];
            if (
                erased.Contains((orgId, reference.ConnectionId, reference.CustomerId))
                || !TryReserveReference(existing, reference)
            )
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

        var existing = await LoadExistingReferenceKeysAsync(
            references.Select(x => (x.ClinicId, x.ConnectionId)),
            ct
        );

        var added = 0;
        foreach (var reference in references)
        {
            var orgId = clinicOrgs[reference.ClinicId];
            if (
                erased.Contains((orgId, reference.ConnectionId, reference.CustomerId))
                || !TryReserveReference(existing, reference)
            )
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
        var current = await Scope.FindReferenceAsync(reference.ClinicId, reference.PatientId, ct);
        if (current is not null)
        {
            if (
                current.ConnectionId == reference.ConnectionId
                && current.CustomerId == reference.CustomerId
                && string.Equals(
                    current.CustomerKey,
                    reference.CustomerKey,
                    StringComparison.OrdinalIgnoreCase
                )
            )
            {
                await transaction.CommitAsync(ct);
                return;
            }
            throw new ConflictException("O cliente já tem uma ligação XD. A substituição exige revisão.");
        }
        await EnsureReferenceDoesNotCollideAsync(db, reference, ct);
        db.CustomerReferences.Add(reference);
        Audit(reference.ClinicId, actor, "Patient.LinkedToXd", reference.PatientId);
        await Save(ct);
        await transaction.CommitAsync(ct);
    }

    private sealed record ReferenceReservation(
        HashSet<(Guid ClinicId, Guid ConnectionId, int CustomerId)> CustomerIds,
        HashSet<(Guid ClinicId, Guid ConnectionId, string CustomerKey)> CustomerKeys,
        HashSet<(Guid ClinicId, Guid PatientId)> Patients
    );

    private async Task<ReferenceReservation> LoadExistingReferenceKeysAsync(
        IEnumerable<(Guid ClinicId, Guid ConnectionId)> scopes,
        CancellationToken ct
    )
    {
        var clinicIds = scopes.Select(x => x.ClinicId).Distinct().ToArray();
        var rows = await db
            .CustomerReferences.AsNoTracking()
            .Where(x => clinicIds.Contains(x.ClinicId))
            .Select(x => new
            {
                x.ClinicId,
                x.ConnectionId,
                x.CustomerId,
                x.CustomerKey,
                x.PatientId,
            })
            .ToListAsync(ct);
        var customerIds = rows.Select(x => (x.ClinicId, x.ConnectionId, x.CustomerId)).ToHashSet();
        var customerKeys = rows.Select(x => (x.ClinicId, x.ConnectionId, x.CustomerKey.ToUpperInvariant()))
            .ToHashSet();
        var patients = rows.Select(x => (x.ClinicId, x.PatientId)).ToHashSet();
        return new(customerIds, customerKeys, patients);
    }

    private static bool TryReserveReference(
        ReferenceReservation reservation,
        ExternalCustomerReference reference
    )
    {
        var idKey = (reference.ClinicId, reference.ConnectionId, reference.CustomerId);
        var textKey = (reference.ClinicId, reference.ConnectionId, reference.CustomerKey.ToUpperInvariant());
        var patientKey = (reference.ClinicId, reference.PatientId);
        if (
            reservation.CustomerIds.Contains(idKey)
            || reservation.CustomerKeys.Contains(textKey)
            || reservation.Patients.Contains(patientKey)
        )
            return false;
        reservation.CustomerIds.Add(idKey);
        reservation.CustomerKeys.Add(textKey);
        reservation.Patients.Add(patientKey);
        return true;
    }

    internal static async Task EnsureReferenceDoesNotCollideAsync(
        ApplicationDbContext db,
        ExternalCustomerReference reference,
        CancellationToken ct
    )
    {
        var normalizedKey = reference.CustomerKey.ToLowerInvariant();
        if (
            await db.CustomerReferences.AnyAsync(
                x =>
                    x.ClinicId == reference.ClinicId
                    && x.ConnectionId == reference.ConnectionId
                    && x.CustomerId == reference.CustomerId,
                ct
            )
        )
            throw new ConflictException("Este cliente XD já está associado a uma ficha neste gabinete.");
        if (
            await db.CustomerReferences.AnyAsync(
                x =>
                    x.ClinicId == reference.ClinicId
                    && x.ConnectionId == reference.ConnectionId
                    && x.CustomerKey.ToLower() == normalizedKey,
                ct
            )
        )
            throw new ConflictException(
                "Já existe uma ficha associada à mesma chave de cliente XD neste gabinete."
            );
        if (
            await db.CustomerReferences.AnyAsync(
                x => x.ClinicId == reference.ClinicId && x.PatientId == reference.PatientId,
                ct
            )
        )
            throw new ConflictException("O cliente já tem uma ligação XD. A substituição exige revisão.");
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
}
