using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Admin.Core.Services;

public sealed class OrganizationLeaderAdministrationService(AdminDbContext db, TimeProvider clock)
{
    public async Task<IReadOnlyList<OrganizationLeaderView>> ListAsync(
        Guid organizationId,
        CancellationToken ct
    ) =>
        await db
            .OrganizationLeaders.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId)
            .Select(x => new OrganizationLeaderView(x.UserId, x.Active, x.Version))
            .ToListAsync(ct);

    /// <returns>Null when the supplied version has become obsolete.</returns>
    public async Task<OrganizationLeaderView?> SetAsync(
        string actor,
        Guid organizationId,
        string userId,
        SetLeader request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var subscriptionId = await db
            .Database.SqlQuery<Guid>(
                $"SELECT \"Id\" AS \"Value\" FROM admin.subscriptions WHERE \"OrganizationId\" = {organizationId} FOR UPDATE"
            )
            .SingleOrDefaultAsync(ct);
        if (subscriptionId == Guid.Empty)
            throw new AdminNotFoundException("Organização não encontrada.");
        if (
            !await db
                .Database.SqlQuery<string>(
                    $"SELECT \"Id\" AS \"Value\" FROM public.\"AspNetUsers\" WHERE \"Id\" = {userId}"
                )
                .AnyAsync(ct)
        )
            throw new AdminNotFoundException("Conta não encontrada.");
        var leader = await db.OrganizationLeaders.SingleOrDefaultAsync(
            x => x.OrganizationId == organizationId && x.UserId == userId,
            ct
        );
        if ((leader?.Version ?? 0) != request.Version)
            return null;
        if (leader is null)
        {
            leader = new(organizationId, userId);
            db.OrganizationLeaders.Add(leader);
            if (!request.Active)
                leader.SetActive(false);
        }
        else
            leader.SetActive(request.Active);
        db.CommercialAuditEntries.Add(
            new(
                Guid.NewGuid(),
                actor,
                "Organization.LeaderChanged",
                "Organization",
                organizationId,
                null,
                clock.GetUtcNow()
            )
        );
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(leader.UserId, leader.Active, leader.Version);
    }
}
