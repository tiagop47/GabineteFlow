using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class EquipmentRepository(ApplicationDbContext db, TimeProvider clock) : IEquipmentRepository
{
    private const string DuplicateName = "Já existe uma máquina com este nome no gabinete.";

    public async Task<IReadOnlyList<EquipmentView>> ListAsync(Guid clinic, CancellationToken ct) =>
        await db
            .Equipment.AsNoTracking()
            .Where(x => x.ClinicId == clinic)
            .OrderByDescending(x => x.Active)
            .ThenBy(x => x.Name)
            .Select(x => new EquipmentView(
                x.Id,
                x.Name,
                x.Active,
                x.Version,
                x.Published,
                x.PublicDescription
            ))
            .ToListAsync(ct);

    public async Task<EquipmentView> CreateAsync(
        ClinicContext context,
        CreateEquipment request,
        CancellationToken ct
    )
    {
        var entity = new Equipment(
            context.ClinicId,
            request.Name,
            request.Published,
            request.PublicDescription
        );
        db.Equipment.Add(entity);
        Audit(context, "Equipment.Created", entity.Id);
        await SaveAsync(ct);
        return View(entity);
    }

    // Deactivating keeps existing bookings (and their overlap protection) but blocks new ones.
    public async Task<EquipmentView> UpdateAsync(
        ClinicContext context,
        Guid id,
        UpdateEquipment request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AvailabilityRepository.LockEquipmentAsync(db, context.ClinicId, id, ct);
        var entity =
            await db.Equipment.SingleOrDefaultAsync(x => x.ClinicId == context.ClinicId && x.Id == id, ct)
            ?? throw new NotFoundException();
        if (entity.Version != request.Version)
            throw new StaleVersionException();
        var deactivated = entity.Active && !request.Active;
        entity.Update(
            request.Name,
            request.Active,
            request.PublishedSpecified ? request.Published ?? false : entity.Published,
            request.PublicDescriptionSpecified ? request.PublicDescription : entity.PublicDescription
        );
        Audit(context, deactivated ? "Equipment.Deactivated" : "Equipment.Updated", id);
        await SaveAsync(ct);
        await transaction.CommitAsync(ct);
        return View(entity);
    }

    private static EquipmentView View(Equipment entity) =>
        new(
            entity.Id,
            entity.Name,
            entity.Active,
            entity.Version,
            entity.Published,
            entity.PublicDescription
        );

    private void Audit(ClinicContext context, string action, Guid resource) =>
        db.AuditEntries.Add(new(context.ClinicId, context.ActorId, action, resource, clock.GetUtcNow()));

    private async Task SaveAsync(CancellationToken ct)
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
            throw new ConflictException(DuplicateName);
        }
    }
}
