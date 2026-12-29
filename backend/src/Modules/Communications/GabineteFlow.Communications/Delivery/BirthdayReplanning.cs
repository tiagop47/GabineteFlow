using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Communications;

internal static class BirthdayReplanning
{
    public static IQueryable<OutboxMessage> EligibleRows(DbContext db, Guid organizationId)
    {
        return db.Set<OutboxMessage>()
            .Where(x =>
                x.OrganizationId == organizationId
                && x.Channel == "sms"
                && x.MessageType == BirthdaySchedule.MessageType
                && x.Status == OutboxMessageStatus.Failed
                && x.SubmissionStarted == false
                && x.AnySubmissionStarted == false
                && x.ExpiresAt != null
                && x.BirthdayPatientId != null
                && x.AcceptedAt == null
                && x.DeliveredAt == null
                && x.ExternalMessageId == null
                && !x.Recipient.StartsWith(ErasedRecipient.Prefix)
                // A terminal debit and refund cannot be replayed against the immutable legacy wallet ledger.
                && !db.Set<SmsLedgerEntry>()
                    .Any(ledger =>
                        ledger.OrganizationId == organizationId
                        && ledger.MessageId == x.Id
                        && ledger.Kind == SmsLedgerKind.Reserve
                    )
            );
    }

    public static async Task<bool> TryRescheduleAsync(DbContext db, OutboxMessage plan, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var patientId = plan.BirthdayPatientId!.Value;
        await db.LockPatientMessagesAsync(plan.OrganizationId, patientId, ct);
        var affected = await EligibleRows(db, plan.OrganizationId)
            .Where(x =>
                x.EventKey == plan.EventKey
                && x.BirthdayPatientId == patientId
                && x.ExpiresAt <= plan.NextAttemptAt
                && db.Set<Patient>()
                    .Any(p =>
                        p.OrganizationId == plan.OrganizationId
                        && p.Id == patientId
                        && p.Active
                        && !p.IsAnonymized
                    )
            )
            .ExecuteUpdateAsync(
                set =>
                    set.SetProperty(x => x.ClinicId, plan.ClinicId)
                        .SetProperty(x => x.Recipient, plan.Recipient)
                        .SetProperty(x => x.RecipientName, plan.RecipientName)
                        .SetProperty(x => x.Content, plan.Content)
                        .SetProperty(x => x.BirthdayConnectionId, plan.BirthdayConnectionId)
                        .SetProperty(x => x.Segments, plan.Segments)
                        .SetProperty(x => x.ExpiresAt, plan.ExpiresAt)
                        .SetProperty(x => x.NextAttemptAt, plan.NextAttemptAt)
                        .SetProperty(x => x.FailedAt, (DateTimeOffset?)null)
                        .SetProperty(x => x.LastError, (string?)null)
                        .SetProperty(x => x.AttemptCount, plan.AttemptCount)
                        .SetProperty(x => x.MaxAttempts, plan.MaxAttempts)
                        .SetProperty(x => x.Status, OutboxMessageStatus.Pending),
                ct
            );
        await transaction.CommitAsync(ct);
        return affected == 1;
    }
}
