using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Communications;

public static class RestoredSmsQuarantine
{
    public static Task<int> ApplyAsync(DbContext db, Guid organizationId, CancellationToken ct)
    {
        var replannable = BirthdayReplanning.EligibleRows(db, organizationId);
        return db.Set<OutboxMessage>()
            .Where(x =>
                x.OrganizationId == organizationId
                && x.Channel == "sms"
                && (
                    x.Status == OutboxMessageStatus.Pending
                    || x.Status == OutboxMessageStatus.Processing
                    || replannable.Any(row => row.Id == x.Id)
                )
            )
            .ExecuteUpdateAsync(
                set =>
                    set.SetProperty(x => x.Status, OutboxMessageStatus.Unknown)
                        .SetProperty(x => x.SubmissionStarted, (bool?)null)
                        .SetProperty(
                            x => x.LastError,
                            x =>
                                x.Recipient.StartsWith(ErasedRecipient.Prefix)
                                    ? null
                                    : "SMS em quarentena após restauro; confirme o resultado com o fornecedor."
                        ),
                ct
            );
    }
}
