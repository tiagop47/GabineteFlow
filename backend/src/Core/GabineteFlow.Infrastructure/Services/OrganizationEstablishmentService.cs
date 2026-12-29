using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Repositories;
using GabineteFlow.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Services;

public sealed class OrganizationEstablishmentService(
    ApplicationDbContext db,
    ICallerContextAccessor caller,
    TimeProvider clock
) : IOrganizationEstablishmentService
{
    private readonly TeamAdminScope scope = new(db, caller, clock);

    private EstablishmentExecutionContext Workspace => scope.Workspace;

    public async Task<OrganizationEstablishmentView> CreateEstablishmentAsync(
        CreateOrganizationEstablishment request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await using var admin = await AdminAsync(ct);
        await LockOrganizationAsync(admin, ct);
        var tenant = Workspace;
        var now = clock.GetUtcNow();
        var establishment = new Establishment(
            Guid.NewGuid(),
            tenant.OrganizationId,
            request.Name,
            request.TimeZone ?? "Europe/Lisbon",
            now
        );

        // Both ownership records and the operational workspace commit together.
        // Organization leadership already grants access; no extra user seat is created.
        admin.Establishments.Add(establishment);
        db.Clinics.Add(new Clinic(establishment.Id, establishment.Name, establishment.TimeZone));
        db.ClinicOrganizations.Add(new ClinicOrganization(establishment.Id, tenant.OrganizationId));
        admin.CommercialAuditEntries.Add(
            new CommercialAuditEntry(
                Guid.NewGuid(),
                tenant.UserId,
                "Establishment.Created",
                "Establishment",
                establishment.Id,
                $"Name={establishment.Name}",
                now
            )
        );
        Audit("Establishment.Created", establishment.Id);
        await admin.SaveChangesAsync(ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new OrganizationEstablishmentView(
            establishment.Id,
            establishment.OrganizationId,
            establishment.Name,
            establishment.TimeZone,
            establishment.Active,
            establishment.CreatedAt
        );
    }

    public async Task<IReadOnlyList<OrganizationEstablishmentView>> ListEstablishmentsAsync(
        CancellationToken ct
    )
    {
        await using var admin = await AdminAsync(ct);
        return await admin
            .Establishments.AsNoTracking()
            .Where(x => x.OrganizationId == Workspace.OrganizationId)
            .OrderBy(x => x.Name)
            .Select(x => new OrganizationEstablishmentView(
                x.Id,
                x.OrganizationId,
                x.Name,
                x.TimeZone,
                x.Active,
                x.CreatedAt
            ))
            .ToListAsync(ct);
    }

    public async Task<OrganizationEstablishmentView> UpdateEstablishmentAsync(
        Guid id,
        UpdateOrganizationEstablishment request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Shared with availability and appointment writers so the guard cannot race a first schedule or booking.
        await AvailabilityRepository.LockClinicAsync(db, id, ct);
        await using var admin = await AdminAsync(ct);
        await LockOrganizationAsync(admin, ct);
        var establishment =
            await admin
                .Establishments.Where(x => x.Id == id && x.OrganizationId == Workspace.OrganizationId)
                .ForUpdate()
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        if (
            establishment.Name != request.PreviousName
            || establishment.TimeZone != request.PreviousTimeZone
            || establishment.Active != request.PreviousActive
        )
        {
            throw new StaleVersionException();
        }

        if (!request.Active && id == Workspace.EstablishmentId)
        {
            throw new ConflictException(
                "Selecione outro gabinete ativo antes de suspender o gabinete em uso. Deve manter um gabinete ativo para gerir a organização."
            );
        }

        if (
            !await db.ClinicOrganizations.AnyAsync(
                x => x.ClinicId == id && x.OrganizationId == Workspace.OrganizationId,
                ct
            )
        )
        {
            throw new ConflictException("A associação operacional do gabinete à empresa não é válida.");
        }

        var clinic =
            await db.Clinics.Where(x => x.Id == id).ForUpdate().SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        var previousEstablishmentTimeZone = establishment.TimeZone;
        establishment.UpdateDetails(request.Name, request.TimeZone);
        var effectiveCurrentZone = ClinicTimeZoneChangeGuard.IsTimeZoneChanging(
            clinic.TimeZone,
            establishment.TimeZone
        )
            ? clinic.TimeZone
            : previousEstablishmentTimeZone;
        await ClinicTimeZoneChangeGuard.EnsureCanChangeAsync(
            db,
            id,
            effectiveCurrentZone,
            establishment.TimeZone,
            clock.GetUtcNow(),
            ct
        );
        if (request.Active)
        {
            establishment.Activate();
        }
        else
        {
            establishment.Deactivate();
        }

        clinic.Update(establishment.Name, establishment.TimeZone);
        admin.CommercialAuditEntries.Add(
            new CommercialAuditEntry(
                Guid.NewGuid(),
                Workspace.UserId,
                "Establishment.Updated",
                "Establishment",
                id,
                $"Active={establishment.Active}",
                clock.GetUtcNow()
            )
        );
        Audit("Establishment.Updated", id);
        await admin.SaveChangesAsync(ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new OrganizationEstablishmentView(
            establishment.Id,
            establishment.OrganizationId,
            establishment.Name,
            establishment.TimeZone,
            establishment.Active,
            establishment.CreatedAt
        );
    }

    private Task<AdminDbContext> AdminAsync(CancellationToken ct)
    {
        return scope.AdminAsync(ct);
    }

    private Task<Subscription> LockOrganizationAsync(AdminDbContext admin, CancellationToken ct)
    {
        return scope.LockOrganizationAsync(admin, ct);
    }

    private void Audit(string action, Guid id)
    {
        scope.Audit(action, id);
    }
}
