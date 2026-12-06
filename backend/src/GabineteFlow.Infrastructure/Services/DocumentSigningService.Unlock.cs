using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Services;

public sealed partial class DocumentSigningService
{
    // ---------------------------------------------------------------- PIN exit (tablet)

    public async Task UnlockAsync(
        SigningSessionClaims session,
        SigningUnlockRequest request,
        CancellationToken ct
    )
    {
        if (!StaffPinCredential.IsValidFormat(request.Pin))
            throw new DomainException("O PIN deve ter entre 4 e 8 algarismos.");
        // A session already ended elsewhere (cancelled, superseded, anonymized) still needs the PIN: its cookie keeps
        // the team API locked on this device until a team member clears it.
        var head = await SessionHeadAsync(session, ct);
        var staffId = UnlockStaffId(head, request);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // PIN changes and unlock serialize on staff before taking any patient lock.
        await StaffConcurrency.LockAsync(db, head.OrganizationId, staffId, ct);
        var staff = await ResolveUnlockStaffAsync(head, staffId, ct);
        await AvailabilityRepository.LockPatientAsync(db, head.ClinicId, head.PatientId, ct);
        var row = await LockedSessionRowAsync(session, ct);
        var credential =
            await db
                .StaffPinCredentials.Where(x =>
                    x.OrganizationId == head.OrganizationId && x.StaffMemberId == staff.Id
                )
                .ForUpdate()
                .SingleOrDefaultAsync(ct)
            ?? throw PinRefused();
        var now = clock.GetUtcNow();
        if (credential.IsLocked(now))
            throw PinRefused();
        if (
            PinHasher.VerifyHashedPassword(credential, credential.PinHash, request.Pin!)
            == PasswordVerificationResult.Failed
        )
        {
            // The failure counts even though the request is refused.
            credential.Failed(now);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            throw PinRefused();
        }
        credential.Succeeded();
        EndSessionIfOpen(row, now, "Unlocked", staff.UserId);
        db.AuditEntries.Add(new(row.ClinicId, staff.UserId, SessionUnlocked, row.Id, now));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>The unlocking staff member: explicit choice, the issuer when asked, or the witness by default.
    /// Anyone without a PIN-capable exit role is refused before the PIN is even checked.</summary>
    private static Guid UnlockStaffId(SigningRequest head, SigningUnlockRequest request) =>
        request.StaffMemberId
        ?? (
            string.Equals(request.Actor, "issuer", StringComparison.OrdinalIgnoreCase)
            && head.CreatedByStaffMemberId is { } issuerId
                ? issuerId
                : head.WitnessStaffMemberId
        );

    private async Task<StaffRef> ResolveUnlockStaffAsync(
        SigningRequest head,
        Guid staffId,
        CancellationToken ct
    )
    {
        var staff =
            await db
                .StaffMembers.AsNoTracking()
                .Where(x => x.OrganizationId == head.OrganizationId && x.Id == staffId && x.Active)
                .Select(x => new { x.Id, x.UserId })
                .SingleOrDefaultAsync(ct)
            ?? throw PinRefused();
        var staffAccess = await access.ResolveContextAsync(staff.UserId, head.ClinicId, ct);
        if (
            staffAccess.Status != EstablishmentAccessStatus.Authorized
            || staffAccess.Context is not { } context
            || context.EstablishmentId != head.ClinicId
            || (context.UserRole is not ("Admin" or "Reception") && context.OrganizationRole != "Leader")
        )
            throw PinRefused();
        return new(staff.Id, staff.UserId);
    }
}
