using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Services;

public sealed partial class DocumentSigningService
{
    // ---------------------------------------------------------------- PIN

    public async Task SetPinAsync(
        EstablishmentExecutionContext tenant,
        Guid staffMemberId,
        SetStaffPin request,
        CancellationToken ct
    )
    {
        await RequirePinManagerAsync(tenant, staffMemberId, ct);
        if (!StaffPinCredential.IsValidFormat(request.Pin))
            throw new DomainException("O PIN deve ter entre 4 e 8 algarismos.");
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
        db.AuditEntries.Add(new(tenant.EstablishmentId, tenant.UserId, "StaffPin.Set", staffMemberId, now));
        await db.SaveChangesAsync(ct);
    }

    public async Task RemovePinAsync(
        EstablishmentExecutionContext tenant,
        Guid staffMemberId,
        CancellationToken ct
    )
    {
        await RequirePinManagerAsync(tenant, staffMemberId, ct);
        var credential = await db
            .StaffPinCredentials.Where(x =>
                x.OrganizationId == tenant.OrganizationId && x.StaffMemberId == staffMemberId
            )
            .SingleOrDefaultAsync(ct);
        if (credential is null)
            return;
        db.StaffPinCredentials.Remove(credential);
        db.AuditEntries.Add(
            new(tenant.EstablishmentId, tenant.UserId, "StaffPin.Removed", staffMemberId, clock.GetUtcNow())
        );
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The leader manages every PIN of the organization; any other member only their own.</summary>
    private async Task RequirePinManagerAsync(
        EstablishmentExecutionContext tenant,
        Guid staffMemberId,
        CancellationToken ct
    )
    {
        var member =
            await db
                .StaffMembers.AsNoTracking()
                .Where(x => x.OrganizationId == tenant.OrganizationId && x.Id == staffMemberId)
                .Select(x => new { x.UserId })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        if (tenant.OrganizationRole != "Leader" && member.UserId != tenant.UserId)
            throw new UnauthorizedAccessException("Só o líder pode definir o PIN de outro colaborador.");
    }
}
