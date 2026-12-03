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

public sealed partial class ClinicRepository
{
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
}
