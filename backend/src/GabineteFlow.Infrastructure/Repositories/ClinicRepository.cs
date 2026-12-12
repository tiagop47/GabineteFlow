using System.Globalization;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Mappers;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Invoicing;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed partial class ClinicRepository(
    ApplicationDbContext db,
    TimeProvider clock,
    GabineteFlow.Scheduling.Abstractions.AgendaAccessContext? access = null,
    Microsoft.AspNetCore.Http.IHttpContextAccessor? http = null,
    IEstablishmentDirectory? directory = null,
    IEstablishmentAccessService? entitlements = null,
    FiscalPlanner? fiscalPlanner = null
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
            MatchingPatients(
                    OrganizationPatients(clinic)
                        .AsNoTracking()
                        .Where(x =>
                            archived
                                ? !x.Active && !x.IsAnonymized && x.ArchivedUtc != null
                                : x.ArchivedUtc == null
                        ),
                    query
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
        // Shared with availability and appointment writers so the guard cannot race a first schedule or booking.
        await AvailabilityRepository.LockClinicAsync(db, context.ClinicId, ct);
        var current =
            await db
                .Clinics.AsNoTracking()
                .Where(c => c.Id == context.ClinicId)
                .ForUpdate()
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        var matches = request.Version.HasValue
            ? current.Version == request.Version.Value
            : current.Name == request.OriginalName
                && current.TimeZone == request.OriginalTimeZone
                && (
                    !request.OriginalTicketWidthMm.HasValue
                    || current.TicketWidthMm == request.OriginalTicketWidthMm.Value
                );
        if (!matches)
            throw new StaleVersionException();

        await Services.ClinicTimeZoneChangeGuard.EnsureCanChangeAsync(
            db,
            context.ClinicId,
            current.TimeZone,
            request.TimeZone,
            clock.GetUtcNow(),
            ct
        );

        var updated = await db
            .Clinics.Where(c => c.Id == context.ClinicId && c.Version == current.Version)
            .ExecuteUpdateAsync(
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
