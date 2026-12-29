using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Communications;

public static class SmsAccountChangeGuard
{
    internal static Task LockAsync(DbContext db, Guid organizationId, CancellationToken ct)
    {
        return db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({$"sms-account-change:{organizationId:N}"}, 0))",
            ct
        );
    }

    public static async Task<bool> HasUnresolvedSubmissionsAsync(
        DbContext adminDb,
        Guid organizationId,
        CancellationToken ct
    )
    {
        if (adminDb.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("SMS account changes require an active transaction.");
        }

        // The claim takes the same lock before it commits and can load the account.
        await LockAsync(adminDb, organizationId, ct);
        // The Admin model does not own the outbox. Read it on the account writer's transaction.
        return await adminDb
            .Database.SqlQuery<bool>(
                $"""
                 SELECT EXISTS (
                     SELECT 1 FROM communications.outbox_messages
                     WHERE "OrganizationId" = {organizationId} AND "Channel" = 'sms' AND "OperatorClosedAt" IS NULL
                         AND "Status" IN ({(int)OutboxMessageStatus.Unknown}, {(int)
                             OutboxMessageStatus.Processing})
                 ) AS "Value"
                 """
            )
            .SingleAsync(ct);
    }
}
