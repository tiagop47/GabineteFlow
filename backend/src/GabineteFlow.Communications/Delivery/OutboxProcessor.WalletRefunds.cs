using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Communications;

internal sealed partial class OutboxProcessor
{
    private async Task ReconcileWalletRefundsAsync(
        IServiceProvider services,
        DbContext db,
        CancellationToken ct
    )
    {
        if (services.GetRequiredService<ISmsCredits>() is not SmsCreditService credits)
            return;

        // An existing wallet debit can outlive a switch to billing by the provider.
        var pending = await SmsCreditService
            .PendingRefunds(db)
            .OrderBy(x => x.FailedAt ?? x.CreatedAt)
            .ThenBy(x => x.Id)
            .Select(x => new { x.OrganizationId, x.Id })
            .Take(BatchSize)
            .ToListAsync(ct);
        foreach (var message in pending)
        {
            ct.ThrowIfCancellationRequested();
            await TryRefundWalletAsync(
                credits,
                message.OrganizationId,
                message.Id,
                "SMS não enviado: devolução reconciliada"
            );
        }
    }
}
