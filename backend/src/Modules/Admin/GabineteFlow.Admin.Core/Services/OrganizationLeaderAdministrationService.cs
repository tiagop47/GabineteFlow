using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Admin.Core.Services;

public sealed class OrganizationLeaderAdministrationService(AdminDbContext db, TimeProvider clock)
{
    public async Task<IReadOnlyList<OrganizationLeaderView>> ListAsync(
        Guid organizationId,
        CancellationToken ct
    )
    {
        return await db
            .OrganizationLeaders.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId)
            .Select(x => new OrganizationLeaderView(x.UserId, x.Active, x.Version))
            .ToListAsync(ct);
    }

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
            .Subscriptions.Where(x => x.OrganizationId == organizationId)
            .Select(x => x.Id)
            .ForUpdate()
            .SingleOrDefaultAsync(ct);
        if (subscriptionId == Guid.Empty)
        {
            throw new AdminNotFoundException("Organização não encontrada.");
        }

        if (!await db.Accounts.AnyAsync(x => x.Id == userId, ct))
        {
            throw new AdminNotFoundException("Conta não encontrada.");
        }

        var leader = await db.OrganizationLeaders.SingleOrDefaultAsync(
            x => x.OrganizationId == organizationId && x.UserId == userId,
            ct
        );
        if ((leader?.Version ?? 0) != request.Version)
        {
            return null;
        }

        if (leader is null)
        {
            leader = new OrganizationLeader(organizationId, userId);
            db.OrganizationLeaders.Add(leader);
            if (!request.Active)
            {
                leader.SetActive(false);
            }
        }
        else
        {
            leader.SetActive(request.Active);
        }

        db.CommercialAuditEntries.Add(
            new CommercialAuditEntry(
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
        return new OrganizationLeaderView(leader.UserId, leader.Active, leader.Version);
    }
}
