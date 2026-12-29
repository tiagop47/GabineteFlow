using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Repositories;
using GabineteFlow.Persistence.Postgres;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Services;

public sealed partial class SigningSessionService
{
    // ---------------------------------------------------------------- PIN exit (tablet)

    public async Task UnlockAsync(
        SigningSessionClaims session,
        SigningUnlockRequest request,
        CancellationToken ct
    )
    {
        if (!StaffPinCredential.IsValidFormat(request.Pin))
        {
            throw new DomainException("O PIN deve ter entre 4 e 8 algarismos.");
        }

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
        var now = clock.GetUtcNow();
        // An exit already recorded on the tablet is final: repeating it is a no-op, PIN or not.
        if (row.TabletExitedAtUtc is not null)
        {
            return;
        }

        // The per-request lock fails closed: the tablet stays locked until the window ends.
        if (row.IsUnlockLocked(now))
        {
            throw PinRefused();
        }

        var credential =
            await db
                .StaffPinCredentials.Where(x =>
                    x.OrganizationId == head.OrganizationId && x.StaffMemberId == staff.Id
                )
                .ForUpdate()
                .SingleOrDefaultAsync(ct)
            ?? throw PinRefused();
        // The credential lock only refuses PIN exits; the member keeps working and logging in.
        if (credential.IsLocked(now))
        {
            throw PinRefused();
        }

        if (
            PinHasher.VerifyHashedPassword(credential, credential.PinHash, request.Pin!)
            == PasswordVerificationResult.Failed
        )
        {
            // The failure counts on the request and, across requests, on the credential.
            row.RegisterUnlockFailure(now);
            credential.Failed(now);
            if (row.IsUnlockLocked(now))
            {
                if (row.Status == SigningRequestStatus.Pending && !row.IsExpired(now))
                {
                    row.Cancel("PinAttemptsExceeded", null, now);
                }
                else
                {
                    row.Expire(now);
                }

                // The PIN was never verified: the actor is the tablet session, not the member
                // whose credential was tried. Only a verified exit attributes the member.
                db.AuditEntries.Add(
                    new AuditEntry(
                        row.ClinicId,
                        $"tablet:{session.SessionId:N}",
                        "SigningSession.UnlockBlocked",
                        row.Id,
                        now
                    )
                );
            }

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            throw PinRefused();
        }

        credential.Succeeded();
        EndSessionIfOpen(row, now, "Unlocked", staff.UserId);
        row.ExitTablet(now);
        db.AuditEntries.Add(new AuditEntry(row.ClinicId, staff.UserId, SessionUnlocked, row.Id, now));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>
    ///     Only the witness or the issuer of the request may leave the tablet. Any other staff member —
    ///     or a missing issuer — gets the same refusal as a wrong PIN, so the answer reveals nothing.
    /// </summary>
    private static Guid UnlockStaffId(SigningRequest head, SigningUnlockRequest request)
    {
        var staffId =
            request.StaffMemberId
            ?? (
                string.Equals(request.Actor, "issuer", StringComparison.OrdinalIgnoreCase)
                && head.CreatedByStaffMemberId is { } issuerId
                    ? issuerId
                    : head.WitnessStaffMemberId
            );
        if (staffId != head.WitnessStaffMemberId && staffId != head.CreatedByStaffMemberId)
        {
            throw PinRefused();
        }

        return staffId;
    }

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
            || !CanUsePin(context)
        )
        {
            throw PinRefused();
        }

        return new StaffRef(staff.Id, staff.UserId);
    }
}
