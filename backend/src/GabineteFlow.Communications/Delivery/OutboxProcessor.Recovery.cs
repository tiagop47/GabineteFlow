using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Communications;

internal sealed partial class OutboxProcessor
{
    private async Task RecoverInterruptedClaimsAsync(
        DbContext db,
        DateTimeOffset cutoff,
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
            .Select(x => new Claimed(x.Id, x.OrganizationId, x.NextAttemptAt, x.Channel))
            .Take(BatchSize)
            .ToListAsync(ct);
        foreach (var claim in claims)
            await RequeueUnsubmittedClaimAsync(db, claim, ct);
    }

    private async Task RequeueUnsubmittedClaimAsync(DbContext db, Claimed claim, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var locked = await db
            .Database.SqlQuery<bool>(
                $"SELECT pg_try_advisory_xact_lock(hashtextextended({ReservationLock(claim.Id)}, 0)) AS \"Value\""
            )
            .SingleAsync(ct);
        if (!locked)
            return;

        var message = await CurrentClaim(db, claim)
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.SubmissionStarted == false, ct);
        if (message is null)
            return;
        var requeued = await CurrentClaim(db, claim)
            .Where(x => x.SubmissionStarted == false)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, OutboxMessageStatus.Pending), ct);
        if (requeued != 1)
            return;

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
            $"SELECT pg_advisory_xact_lock(hashtextextended({ReservationLock(claim.Id)}, 0))",
            ct
        );
        if (!await CurrentClaim(db, claim).AnyAsync(ct))
            return null;

        var reserved = await ReserveQuotaAndCreditsAsync(attempt, context, claim.Channel == "sms", ct);
        if (reserved is null || !await ReserveCooldownAsync(attempt, context, ct))
            return null;
        if (!await PrepareProviderRequestAsync(db, claim, attempt, context, ct))
            return null;

        // The durable marker precedes HTTP. Do not keep database locks during the request.
        await transaction.CommitAsync(ct);
        return reserved;
    }

    private static string ReservationLock(Guid id) => $"outbox-reservations:{id:N}";

    private static IQueryable<OutboxMessage> CurrentClaim(DbContext db, Claimed claim) =>
        db.Set<OutboxMessage>()
            .Where(x =>
                x.Id == claim.Id
                && x.OrganizationId == claim.OrganizationId
                && x.Status == OutboxMessageStatus.Processing
                && x.NextAttemptAt == claim.NextAttemptAt
            );
}
