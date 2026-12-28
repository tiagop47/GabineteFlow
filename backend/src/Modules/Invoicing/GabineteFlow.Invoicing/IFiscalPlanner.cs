using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Invoicing;

/// <summary>Port for planning fiscal documents atomically within an operational transaction.</summary>
public interface IFiscalPlanner
{
    void SignalCommitted();

    Task PlanSaleAsync(
        Guid organization,
        Sale sale,
        CashMovement movement,
        bool pack,
        DateOnly localDay,
        string timeZone,
        CancellationToken ct
    );

    Task PlanCashAsync(
        Guid organization,
        CashMovement movement,
        DateOnly paidOn,
        DateOnly? appointmentDay,
        string timeZone,
        CancellationToken ct
    );

    Task RequestSaleVoidAsync(
        Guid organization,
        Guid clinic,
        Guid sale,
        DateTimeOffset now,
        string actor,
        CancellationToken ct
    );
}
