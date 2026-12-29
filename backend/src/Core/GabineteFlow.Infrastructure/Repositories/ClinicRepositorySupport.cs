using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

internal static class ClinicRepositorySupport
{
    public static void Audit(
        ApplicationDbContext db,
        TimeProvider clock,
        Guid clinic,
        string actor,
        string action,
        Guid resource
    )
    {
        db.AuditEntries.Add(new AuditEntry(clinic, actor, action, resource, clock.GetUtcNow()));
    }

    public static Task SaveAsync(ApplicationDbContext db, CancellationToken ct)
    {
        return ClinicPersistence.SaveAsync(db, ct);
    }

    // The caller orders the query before projecting: pages must be stable.
    public static async Task<PagedResult<T>> PageAsync<T>(
        IQueryable<T> query,
        int page,
        int pageSize,
        CancellationToken ct
    )
    {
        var total = await query.CountAsync(ct);
        if (total == 0)
        {
            return new PagedResult<T>([], 1, pageSize, 0);
        }

        var last = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        page = Math.Clamp(page, 1, last);
        var items = await query.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<T>(items, page, pageSize, total);
    }

    public static async Task EnsureActiveEquipmentAsync(
        ApplicationDbContext db,
        Guid clinic,
        Guid? equipment,
        CancellationToken ct
    )
    {
        if (
            equipment.HasValue
            && !await db.Equipment.AnyAsync(x => x.ClinicId == clinic && x.Id == equipment && x.Active, ct)
        )
        {
            throw new DomainException("A máquina selecionada não existe neste gabinete ou está desativada.");
        }
    }

    public static async Task<IReadOnlyList<Guid>> AuthorizedHistoryClinicsAsync(
        Guid clinic,
        ICallerContextAccessor? caller,
        AgendaAccessContext? access,
        IEstablishmentDirectory? directory,
        IEstablishmentAccessService? entitlements,
        CancellationToken ct,
        bool clinical = false
    )
    {
        var tenant = caller?.CurrentTenant;
        if (tenant is null)
        {
            return [clinic];
        }

        // A practitioner's clinical access (already limited to own patients by PatientPrivacyService) covers this clinic only.
        if (clinical && access?.OwnAgendaOnly == true)
        {
            return [clinic];
        }

        if (directory is null || entitlements is null)
        {
            throw new UnauthorizedAccessException("Diretório de acessos indisponível.");
        }

        return (await entitlements.ResolveAllAsync(tenant.UserId, ct))
            .Where(x =>
                x.OrganizationId == tenant.OrganizationId
                && x.UserRole is "Admin" or "Reception"
                && (!clinical || x.UserRole == "Admin")
            )
            .Select(x => x.EstablishmentId)
            .ToArray();
    }
}
