using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Communications;

internal sealed partial class OutboxProcessor
{
    // Wallet refund reconciliation only corrects the internal ledger; it runs independently of the delivery gate.
    public async Task ReconcileWalletRefundsAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<ICommunicationsDatabase>().Context;
        await ReconcileWalletRefundsAsync(services, db, ct);
    }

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
