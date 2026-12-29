using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Signing;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Services;

public sealed class StaffPinService(
    ApplicationDbContext db,
    IEstablishmentAccessService access,
    TimeProvider clock
) : IStaffPinService
{
    private static PasswordHasher<StaffPinCredential> PinHasher => DocumentSigningSupport.PinHasher;

    // ---------------------------------------------------------------- PIN

    public async Task SetPinAsync(
        EstablishmentExecutionContext tenant,
        Guid staffMemberId,
        SetStaffPin request,
        CancellationToken ct
    )
    {
        if (!StaffPinCredential.IsValidFormat(request.Pin))
        {
            throw new DomainException("O PIN deve ter entre 4 e 8 algarismos.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // The staff lock also serializes with member deactivation, so the Active check cannot go stale.
        await StaffConcurrency.LockAsync(db, tenant.OrganizationId, staffMemberId, ct);
        var member = await RequirePinManagerAsync(tenant, staffMemberId, ct);
        if (!member.Active)
        {
            throw new NotFoundException();
        }

        await RequirePinRoleAsync(tenant, member.UserId, ct);
        var now = clock.GetUtcNow();
        var credential = await db
            .StaffPinCredentials.Where(x =>
                x.OrganizationId == tenant.OrganizationId && x.StaffMemberId == staffMemberId
            )
            .SingleOrDefaultAsync(ct);
        if (credential is null)
        {
            credential = new StaffPinCredential(tenant.OrganizationId, staffMemberId);
            db.StaffPinCredentials.Add(credential);
        }

        credential.Set(PinHasher.HashPassword(credential, request.Pin!), tenant.UserId, now);
        db.AuditEntries.Add(
            new AuditEntry(tenant.EstablishmentId, tenant.UserId, "StaffPin.Set", staffMemberId, now)
        );
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task RemovePinAsync(
        EstablishmentExecutionContext tenant,
        Guid staffMemberId,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await StaffConcurrency.LockAsync(db, tenant.OrganizationId, staffMemberId, ct);
        await RequirePinManagerAsync(tenant, staffMemberId, ct);
        var credential = await db
            .StaffPinCredentials.Where(x =>
                x.OrganizationId == tenant.OrganizationId && x.StaffMemberId == staffMemberId
            )
            .SingleOrDefaultAsync(ct);
        if (credential is null)
        {
            return;
        }

        db.StaffPinCredentials.Remove(credential);
        db.AuditEntries.Add(
            new AuditEntry(
                tenant.EstablishmentId,
                tenant.UserId,
                "StaffPin.Removed",
                staffMemberId,
                clock.GetUtcNow()
            )
        );
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private async Task RequirePinRoleAsync(
        EstablishmentExecutionContext tenant,
        string userId,
        CancellationToken ct
    )
    {
        // PINs belong to the company, so a leader can manage someone with an exit role in another gabinete.
        if (userId == tenant.UserId)
        {
            if (CanUsePin(tenant))
            {
                return;
            }
        }
        else
        {
            var workspaces = await access.ResolveAllAsync(userId, ct);
            if (
                workspaces.Any(workspace =>
                    workspace.OrganizationId == tenant.OrganizationId && CanUsePin(workspace)
                )
            )
            {
                return;
            }
        }

        throw new UnauthorizedAccessException("SigningPinRoleRequired");
    }

    private static bool CanUsePin(EstablishmentExecutionContext context)
    {
        return SigningPolicy.CanUsePin(context);
    }

    /// <summary>The leader manages every PIN of the organization; any other member only their own.</summary>
    private async Task<(string UserId, bool Active)> RequirePinManagerAsync(
        EstablishmentExecutionContext tenant,
        Guid staffMemberId,
        CancellationToken ct
    )
    {
        var member =
            await db
                .StaffMembers.AsNoTracking()
                .Where(x => x.OrganizationId == tenant.OrganizationId && x.Id == staffMemberId)
                .Select(x => new { x.UserId, x.Active })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        SigningPolicy.RequirePinManager(tenant, member.UserId);
        return (member.UserId, member.Active);
    }
}
