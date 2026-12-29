using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Communications;

/// <summary>Recovers interrupted Processing claims in the communications outbox.</summary>
internal static class OutboxClaimRecovery
{
    public static string ReservationLock(Guid id)
    {
        return $"outbox-reservations:{id:N}";
    }

    public static IQueryable<OutboxMessage> CurrentClaim(DbContext db, OutboxProcessor.Claimed claim)
    {
        return db.Set<OutboxMessage>()
            .Where(x =>
                x.Id == claim.Id
                && x.OrganizationId == claim.OrganizationId
                && x.Status == OutboxMessageStatus.Processing
                && x.NextAttemptAt == claim.NextAttemptAt
            );
    }

    public static async Task RecoverInterruptedClaimsAsync(
        DbContext db,
        DateTimeOffset cutoff,
        int batchSize,
        CancellationToken ct
    )
    {
        var stale = db.Set<OutboxMessage>()
            .Where(x => x.Status == OutboxMessageStatus.Processing && x.NextAttemptAt < cutoff);
        await stale
            .Where(x => x.SubmissionStarted == true || x.SubmissionStarted == null)
            .ExecuteUpdateAsync(
                set =>
                    set.SetProperty(x => x.Status, OutboxMessageStatus.Unknown)
                        .SetProperty(
                            x => x.LastError,
                            x =>
                                x.Recipient.StartsWith(ErasedRecipient.Prefix)
                                    ? null
                                    : "Processamento interrompido; resultado por confirmar com o fornecedor."
                        ),
                ct
            );

        var claims = await stale
            .Where(x => x.SubmissionStarted == false)
            .OrderBy(x => x.NextAttemptAt)
            .Select(x => new OutboxProcessor.Claimed(x.Id, x.OrganizationId, x.NextAttemptAt, x.Channel))
            .Take(batchSize)
            .ToListAsync(ct);
        foreach (var claim in claims)
        {
            await RequeueUnsubmittedClaimAsync(db, claim, ct);
        }
    }

    private static async Task RequeueUnsubmittedClaimAsync(
        DbContext db,
        OutboxProcessor.Claimed claim,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var locked = await db
            .Database.SqlQuery<bool>(
                $"SELECT pg_try_advisory_xact_lock(hashtextextended({ReservationLock(claim.Id)}, 0)) AS \"Value\""
            )
            .SingleAsync(ct);
        if (!locked)
        {
            return;
        }

        var message = await CurrentClaim(db, claim)
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.SubmissionStarted == false, ct);
        if (message is null)
        {
            return;
        }

        var requeued = await CurrentClaim(db, claim)
            .Where(x => x.SubmissionStarted == false)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, OutboxMessageStatus.Pending), ct);
        if (requeued != 1)
        {
            return;
        }

        await SendSafeguards.ReleaseQuotaAsync(db, message, ct);
        await db.Set<CommunicationReservation>()
            .Where(x =>
                x.Id == message.Id
                && x.OrganizationId == message.OrganizationId
                && x.Channel == message.Channel
            )
            .ExecuteDeleteAsync(ct);
        // The wallet debit stays attached to the message across safe retries.
        await transaction.CommitAsync(ct);
    }
}
