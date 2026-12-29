using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Mappers;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Services;
using GabineteFlow.Persistence.Postgres;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class WorkspaceCatalogRepository(
    ApplicationDbContext db,
    TimeProvider clock,
    AgendaAccessContext? access = null,
    ICallerContextAccessor? caller = null
) : IWorkspaceCatalogRepository
{
    private readonly ClinicOrganizationScope scope = new(db, caller);

    private Guid? SessionOrganization => scope.SessionOrganization;

    public Task<Guid> GetOrganizationIdAsync(Guid clinic, CancellationToken ct)
    {
        return scope.RequireOrganizationIdAsync(clinic, ct);
    }

    public async Task<WorkspaceView> GetWorkspaceAsync(Guid clinic, CancellationToken ct)
    {
        return await db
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
    }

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
        {
            throw new StaleVersionException();
        }

        await ClinicTimeZoneChangeGuard.EnsureCanChangeAsync(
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
        {
            throw new StaleVersionException();
        }

        ClinicRepositorySupport.Audit(
            db,
            clock,
            context.ClinicId,
            context.ActorId,
            "Workspace.Updated",
            context.ClinicId
        );
        await ClinicRepositorySupport.SaveAsync(db, ct);
        await transaction.CommitAsync(ct);
        return await GetWorkspaceAsync(context.ClinicId, ct);
    }

    public Task<PagedResult<ServiceView>> ServicesPageAsync(
        Guid clinic,
        string query,
        int page,
        int pageSize,
        bool? active,
        CancellationToken ct
    )
    {
        return ClinicRepositorySupport.PageAsync(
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
    }

    public Task<PagedResult<PractitionerView>> PractitionersPageAsync(
        Guid clinic,
        string query,
        int page,
        int pageSize,
        CancellationToken ct
    )
    {
        return ClinicRepositorySupport.PageAsync(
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
    }

    public async Task<IReadOnlyList<ServiceView>> ListServicesAsync(Guid clinic, CancellationToken ct)
    {
        return await db
            .Services.AsNoTracking()
            .Where(x => x.ClinicId == clinic)
            .OrderBy(x => x.Name)
            .Select(ClinicMappers.AsServiceView)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<PractitionerView>> ListPractitionersAsync(
        Guid clinic,
        CancellationToken ct
    )
    {
        return await (SessionOrganization.HasValue ? TeamPractitioners.Active(db, clinic) : db.Practitioners)
            .AsNoTracking()
            .Where(x =>
                x.ClinicId == clinic
                && (access == null || !access.OwnAgendaOnly || x.Id == access.PractitionerId)
            )
            .OrderBy(x => x.Name)
            .Select(ClinicMappers.AsPractitionerView)
            .ToListAsync(ct);
    }

    public async Task AddServiceAsync(Service service, string actor, CancellationToken ct)
    {
        await using var transaction =
            service.TypeId is not null || service.EquipmentId is not null
                ? await db.Database.BeginTransactionAsync(ct)
                : null;
        await ValidateCatalogTypeAsync(service.ClinicId, service.TypeId, "Service", null, ct);
        await AvailabilityRepository.LockEquipmentAsync(db, service.ClinicId, service.EquipmentId, ct);
        await ClinicRepositorySupport.EnsureActiveEquipmentAsync(
            db,
            service.ClinicId,
            service.EquipmentId,
            ct
        );
        db.Services.Add(service);
        ClinicRepositorySupport.Audit(db, clock, service.ClinicId, actor, "Service.Created", service.Id);
        await ClinicRepositorySupport.SaveAsync(db, ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }
    }

    public async Task AddPractitionerAsync(Practitioner practitioner, string actor, CancellationToken ct)
    {
        await using var transaction = practitioner.TypeId is not null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        await ValidateCatalogTypeAsync(practitioner.ClinicId, practitioner.TypeId, "Practitioner", null, ct);
        db.Practitioners.Add(practitioner);
        ClinicRepositorySupport.Audit(
            db,
            clock,
            practitioner.ClinicId,
            actor,
            "Practitioner.Created",
            practitioner.Id
        );
        await ClinicRepositorySupport.SaveAsync(db, ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }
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
        {
            await LockCatalogTypeAsync(context.ClinicId, typeId, ct);
        }

        await AvailabilityRepository.LockServiceAsync(db, context.ClinicId, id, ct);
        var entity =
            await db.Services.SingleOrDefaultAsync(x => x.ClinicId == context.ClinicId && x.Id == id, ct)
            ?? throw new NotFoundException();
        if (entity.Version != request.Version)
        {
            throw new StaleVersionException();
        }

        await ValidateCatalogTypeAsync(context.ClinicId, request.TypeId, "Service", entity.TypeId, ct, true);
        var equipment = request.EquipmentIdSpecified ? request.EquipmentId : entity.EquipmentId;
        // Keeping a machine that was later deactivated is allowed; choosing a new one requires it active.
        if (equipment != entity.EquipmentId)
        {
            await AvailabilityRepository.LockEquipmentAsync(db, context.ClinicId, equipment, ct);
            await ClinicRepositorySupport.EnsureActiveEquipmentAsync(db, context.ClinicId, equipment, ct);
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
        ClinicRepositorySupport.Audit(db, clock, context.ClinicId, context.ActorId, "Service.Updated", id);
        await ClinicRepositorySupport.SaveAsync(db, ct);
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
        {
            throw new StaleVersionException();
        }

        if (request.Active)
        {
            // A service cannot come back bookable while its machine is out of service.
            await AvailabilityRepository.LockEquipmentAsync(db, context.ClinicId, entity.EquipmentId, ct);
            await ClinicRepositorySupport.EnsureActiveEquipmentAsync(
                db,
                context.ClinicId,
                entity.EquipmentId,
                ct
            );
            entity.Activate();
        }
        else
        {
            entity.Deactivate();
        }

        ClinicRepositorySupport.Audit(
            db,
            clock,
            context.ClinicId,
            context.ActorId,
            request.Active ? "Service.Activated" : "Service.Deactivated",
            id
        );
        await ClinicRepositorySupport.SaveAsync(db, ct);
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
        {
            throw new StaleVersionException();
        }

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
        {
            throw new DomainException(
                "Altere o nome em Funcionários para atualizar todos os gabinetes da pessoa."
            );
        }

        entity.Update(request.Name, request.TypeId);
        ClinicRepositorySupport.Audit(
            db,
            clock,
            context.ClinicId,
            context.ActorId,
            "Practitioner.Updated",
            id
        );
        await ClinicRepositorySupport.SaveAsync(db, ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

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
        {
            throw new StaleVersionException();
        }

        entity.Update(request.Name, request.DescriptionSpecified ? request.Description : entity.Description);
        ClinicRepositorySupport.Audit(
            db,
            clock,
            context.ClinicId,
            context.ActorId,
            "CatalogType.Updated",
            id
        );
        await ClinicRepositorySupport.SaveAsync(db, ct);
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
        {
            throw new StaleVersionException();
        }

        entity.SetActive(request.Active);
        ClinicRepositorySupport.Audit(
            db,
            clock,
            context.ClinicId,
            context.ActorId,
            request.Active ? "CatalogType.Restored" : "CatalogType.Archived",
            id
        );
        await ClinicRepositorySupport.SaveAsync(db, ct);
        await transaction.CommitAsync(ct);
        return entity;
    }

    public async Task<IReadOnlyList<CatalogTypeView>> ListCatalogTypesAsync(Guid clinic, CancellationToken ct)
    {
        return await db
            .CatalogTypes.AsNoTracking()
            .Where(x => x.ClinicId == clinic)
            .OrderBy(x => x.Kind)
            .ThenBy(x => x.Name)
            .Select(x => new CatalogTypeView(x.Id, x.Kind, x.Name, x.Version, x.Active, x.Description))
            .ToListAsync(ct);
    }

    public async Task AddCatalogTypeAsync(CatalogType type, string actor, CancellationToken ct)
    {
        db.CatalogTypes.Add(type);
        ClinicRepositorySupport.Audit(db, clock, type.ClinicId, actor, "CatalogType.Created", type.Id);
        await ClinicRepositorySupport.SaveAsync(db, ct);
    }

    private Task LockCatalogTypeAsync(Guid clinic, Guid id, CancellationToken ct)
    {
        return db.Database.AdvisoryLockAsync($"catalog-type:{clinic}:{id}", ct);
    }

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
        {
            return;
        }

        if (!alreadyLocked)
        {
            await LockCatalogTypeAsync(clinic, id, ct);
        }

        var type = await db
            .CatalogTypes.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Id == id && x.Kind == kind, ct);
        if (type is null)
        {
            throw new DomainException("O tipo selecionado não pertence a este catálogo do gabinete.");
        }

        if (!type.Active && typeId != currentTypeId)
        {
            throw new DomainException("O tipo selecionado está arquivado. Escolha outro tipo.");
        }
    }
}
