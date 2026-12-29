using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Communications;

/// <summary>Operator decision for SMS whose outcome stays unknown (for example after a restore): close it without
/// resending so the uSendit account can be replaced. The status, reference and last error are kept untouched.</summary>
public static class SmsOperatorDisposition
{
    public static string Confirmation(Guid organizationId, IEnumerable<Guid> ids)
    {
        return Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes($"{organizationId:N}:{string.Join("|", ids.Order())}"))
        );
    }

    public static async Task<IReadOnlyList<Guid>> ListOpenUnknownAsync(
        DbContext adminDb,
        Guid organizationId,
        CancellationToken ct
    )
    {
        return await adminDb
            .Database.SqlQuery<Guid>(
                $"""
                SELECT "Id" AS "Value" FROM communications.outbox_messages
                WHERE "OrganizationId" = {organizationId} AND "Channel" = 'sms'
                    AND "Status" = {(int)OutboxMessageStatus.Unknown} AND "OperatorClosedAt" IS NULL
                """
            )
            .ToListAsync(ct);
    }

    /// <summary>Returns the ids closed now; a repeated call closes nothing.</summary>
    public static async Task<IReadOnlyList<Guid>> CloseUnknownWithoutResendAsync(
        DbContext adminDb,
        Guid organizationId,
        DateTimeOffset closedAt,
        Guid[] reviewedIds,
        CancellationToken ct
    )
    {
        if (adminDb.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Closing SMS requires an active transaction.");
        }

        // Same lock as the claim and the account change guard.
        await SmsAccountChangeGuard.LockAsync(adminDb, organizationId, ct);
        return await adminDb
            .Database.SqlQuery<Guid>(
                $"""
                UPDATE communications.outbox_messages SET "OperatorClosedAt" = {closedAt}
                WHERE "OrganizationId" = {organizationId} AND "Channel" = 'sms'
                    AND "Status" = {(int)OutboxMessageStatus.Unknown} AND "OperatorClosedAt" IS NULL
                AND "Id" = ANY({reviewedIds})
                RETURNING "Id" AS "Value"
                """
            )
            .ToListAsync(ct);
    }
}
