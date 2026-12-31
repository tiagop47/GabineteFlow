using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Communications;

/// <summary>Reconciles internal SMS wallet refunds and settlements independently of the delivery gate.</summary>
internal sealed class OutboxWalletRefundReconciler(
    IServiceScopeFactory scopeFactory,
    ILogger logger,
    int batchSize
)
{
    public async Task ReconcileAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<ICommunicationsDatabase>().Context;
        await ReconcileAsync(services, db, ct);
    }

    public async Task ReconcileAsync(IServiceProvider services, DbContext db, CancellationToken ct)
    {
        var credits = services.GetRequiredService<ISmsCredits>();

        // An existing wallet debit can outlive a switch to billing by the provider.
        var pending = await credits.ListPendingRefundsAsync(db, batchSize, ct);
        foreach (var (organizationId, messageId) in pending)
        {
            ct.ThrowIfCancellationRequested();
            await TryRefundWalletAsync(
                credits,
                organizationId,
                messageId,
                "SMS não enviado: devolução reconciliada"
            );
        }

        // An accepted SMS keeps its reservation until the reported charge settles; a lost settlement is
        // retried here with the charge persisted at acceptance, never by resending.
        var settlements = await credits.ListPendingSettlementsAsync(db, batchSize, ct);
        foreach (var (organizationId, messageId, creditsSpent) in settlements)
        {
            ct.ThrowIfCancellationRequested();
            await TrySettleWalletAsync(credits, organizationId, messageId, creditsSpent);
        }
    }

    public async Task TrySettleWalletAsync(
        ISmsCredits credits,
        Guid organizationId,
        Guid messageId,
        int? creditsSpent
    )
    {
        try
        {
            // Idempotent and a no-op without a reservation; never lets a settlement error hide the message state.
            await credits.SettleAsync(organizationId, messageId, creditsSpent, CancellationToken.None);
        }
        catch (Exception ex)
        {
            var (errorType, errorCode) = OutboxProcessor.DescribeFailure(ex);
            logger.LogError(
                "Outbox: acerto de créditos da mensagem {Id} falhou ({ErrorType}, {ErrorCode}).",
                messageId,
                errorType,
                errorCode
            );
        }
    }

    public async Task TryRefundWalletAsync(
        ISmsCredits credits,
        Guid organizationId,
        Guid messageId,
        string reason
    )
    {
        try
        {
            // Idempotent and a no-op without a reservation; never lets a refund error hide the message state.
            await credits.RefundAsync(organizationId, messageId, reason, CancellationToken.None);
        }
        catch (Exception ex)
        {
            var (errorType, errorCode) = OutboxProcessor.DescribeFailure(ex);
            logger.LogError(
                "Outbox: devolução de créditos da mensagem {Id} falhou ({ErrorType}, {ErrorCode}).",
                messageId,
                errorType,
                errorCode
            );
        }
    }
}
