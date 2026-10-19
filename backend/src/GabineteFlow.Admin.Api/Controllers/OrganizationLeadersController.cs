using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Exceptions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Admin.Api.Controllers;

[Route("admin/api/organizations/{organizationId:guid}/leaders")]
public sealed class OrganizationLeadersController(AdminDbContext db, TimeProvider clock) : AdminControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(Guid organizationId, CancellationToken ct) =>
        Ok(
            await db
                .OrganizationLeaders.AsNoTracking()
                .Where(x => x.OrganizationId == organizationId)
                .Select(x => new
                {
                    x.UserId,
                    x.Active,
                    x.Version,
                })
                .ToListAsync(ct)
        );

    [HttpPut("{userId}")]
    public async Task<IActionResult> Set(
        Guid organizationId,
        string userId,
        SetLeader request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var subscription =
            await db
                .Subscriptions.FromSqlInterpolated(
                    $"SELECT * FROM admin.subscriptions WHERE \"OrganizationId\" = {organizationId} FOR UPDATE"
                )
                .SingleOrDefaultAsync(ct)
            ?? throw new AdminNotFoundException("Organização não encontrada.");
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
            return StatusCode(
                412,
                new ProblemDetails
                {
                    Status = 412,
                    Title = "A liderança foi alterada. Atualize antes de guardar.",
                }
            );
        if (request.Active)
        {
            var users = await OrganizationSeats.ActiveUserIds(db, organizationId).ToListAsync(ct);
            if (!users.Contains(userId) && users.Count >= subscription.MaxActiveUsers)
                throw new AdminConflictException(
                    "Foi atingido o limite de utilizadores ativos da organização."
                );
        }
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
                CurrentActorId,
                "Organization.LeaderChanged",
                "Organization",
                organizationId,
                null,
                clock.GetUtcNow()
            )
        );
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Ok(
            new
            {
                leader.UserId,
                leader.Active,
                leader.Version,
            }
        );
    }
}

public sealed record SetLeader(bool Active, int Version);
