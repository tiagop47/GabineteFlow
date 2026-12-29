using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Communications;

internal sealed partial class OutboxProcessor
{
    private async Task<int?> ReserveForSubmissionAsync(
        DbContext db,
        Claimed claim,
        DispatchAttempt attempt,
        DispatchContext context,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // A stale worker must not reserve or release resources belonging to a later claim.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({OutboxClaimRecovery.ReservationLock(claim.Id)}, 0))",
            ct
        );
        if (!await OutboxClaimRecovery.CurrentClaim(db, claim).AnyAsync(ct))
        {
            return null;
        }

        var reserved = await ReserveQuotaAndCreditsAsync(attempt, context, claim.Channel == "sms", ct);
        if (reserved is null || !await ReserveCooldownAsync(attempt, context, ct))
        {
            return null;
        }

        if (!await SendFence.PrepareProviderRequestAsync(db, claim, attempt, context, ct))
        {
            return null;
        }

        // The durable marker precedes HTTP. Do not keep database locks during the request.
        await transaction.CommitAsync(ct);
        return reserved;
    }

    private static IQueryable<OutboxMessage> CurrentClaim(DbContext db, Claimed claim)
    {
        return OutboxClaimRecovery.CurrentClaim(db, claim);
    }
}
