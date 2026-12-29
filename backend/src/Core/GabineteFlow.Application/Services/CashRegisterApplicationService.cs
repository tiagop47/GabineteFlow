using System.Globalization;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Services;

namespace GabineteFlow.Application.Services;

public sealed class CashRegisterApplicationService(
    ICashRegisterRepository cash,
    IWorkspaceCatalogRepository workspace,
    IReportsRepository reports,
    IXdIntegrationService xd,
    TimeProvider clock
)
{
    private const string CashClosureAlreadyClosed =
        "O fecho deste dia já foi registado. Para o corrigir, um administrador tem de o reabrir.";

    public CashRegisterApplicationService(
        IClinicRepository store,
        IXdIntegrationService xd,
        TimeProvider clock
    )
        : this(store, store, store, xd, clock) { }

    public async Task<CashMovementView> AddCashMovementAsync(
        ClinicContext context,
        CreateCashMovement request,
        CancellationToken ct
    )
    {
        return (await AddCashMovementAsync(context, request, null, ct)).Movement;
    }

    public async Task<CreatedCashMovement> AddCashMovementAsync(
        ClinicContext context,
        CreateCashMovement request,
        string? idempotencyKey,
        CancellationToken ct
    )
    {
        var movement = CashMovement.Create(
            context.ClinicId,
            request.Type,
            request.Method,
            request.Amount,
            request.Description,
            context.ActorId,
            clock.GetUtcNow(),
            request.AppointmentId,
            request.PatientId,
            idempotencyKey: idempotencyKey
        );
        return await cash.AddCashMovementWithIdempotencyAsync(context, movement, ct);
    }

    private DateOnly CashDate(string? value, TimeZoneInfo zone)
    {
        return CashRegisterCalculator.ParseOrToday(value, clock.GetUtcNow(), zone);
    }

    public async Task<CashRegisterSummary> GetDailyCashRegisterAsync(
        Guid clinic,
        string? dateString,
        CancellationToken ct
    )
    {
        var ws = await workspace.GetWorkspaceAsync(clinic, ct);
        var tz = TimeZoneInfo.FindSystemTimeZoneById(ws.TimeZone);
        var date = CashDate(dateString, tz);
        var (fromUtc, toUtc) = CashRegisterCalculator.DayWindowUtc(date, tz);
        var movements = await cash.ListCashMovementsAsync(clinic, date, fromUtc, toUtc, ct);
        return CashRegisterCalculator.Summarize(date, movements);
    }

    /// <summary>
    ///     Daily close for the leader: revenue split by origin, sessions paid and per-client lines,
    ///     all on the same cash-day base as <see cref="GetDailyCashRegisterAsync" />.
    /// </summary>
    public async Task<DailySummaryReport> GetDailySummaryAsync(
        Guid clinic,
        string? dateString,
        CancellationToken ct
    )
    {
        var ws = await workspace.GetWorkspaceAsync(clinic, ct);
        var tz = TimeZoneInfo.FindSystemTimeZoneById(ws.TimeZone);
        var date = CashDate(dateString, tz);
        var (fromUtc, toUtc) = CashRegisterCalculator.DayWindowUtc(date, tz);
        var snapshot = await reports.GetDailySummarySnapshotAsync(clinic, date, fromUtc, toUtc, ct);
        return DailySummaryCalculator.Build(snapshot, date);
    }

    public async Task<CashReconciliationReport> GetCashReconciliationAsync(
        Guid clinic,
        string? dateString,
        CancellationToken ct
    )
    {
        var summary = await GetDailyCashRegisterAsync(clinic, dateString, ct);
        return await ReconcileWithXdAsync(summary, ct);
    }

    private async Task<CashReconciliationReport> ReconcileWithXdAsync(
        CashRegisterSummary summary,
        CancellationToken ct
    )
    {
        var date = DateOnly.ParseExact(summary.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);

        IReadOnlyList<XdMethodTotal> xdTotals = [];
        IReadOnlyList<XdEmployeeDailyTotal> xdEmployeeTotals = [];
        var xdConnected = false;
        // Without app-issued invoices the day compares as before; per-channel totals need a verified XD scope.
        var invoicingInUse = summary.Movements.Any(x => x.FiscalChannel == FiscalChannel.Moloni);
        var scopeVerified = !invoicingInUse || xd.HasVerifiedReconciliationScope;
        try
        {
            if (scopeVerified && xd.Capabilities.Documents)
            {
                xdTotals = await xd.GetDailyTotalsAsync(date, ct);
                xdEmployeeTotals = await xd.GetDailyTotalsByEmployeeAsync(date, ct);
                xdConnected = true;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            xdConnected = false;
        }

        var xdTotal = xdTotals.Sum(x => x.Total);
        var xdIncome = invoicingInUse
            ? summary
                .Movements.Where(x =>
                    x.Type == CashMovementType.Income && x.FiscalChannel == FiscalChannel.Xd
                )
                .Sum(x => x.Amount)
                - summary
                    .Movements.Where(x =>
                        x.Type == CashMovementType.Expense
                        && (x.SaleId is not null || x.GiftVoucherId is not null)
                        && x.FiscalChannel == FiscalChannel.Xd
                    )
                    .Sum(x => x.Amount)
            : summary.TotalIncome;
        var diff = xdIncome - xdTotal;

        var discrepancies = new List<string>();
        if (xdConnected)
        {
            if (diff > 0)
            {
                discrepancies.Add(
                    $"Registado no GabineteFlow valor superior ao emitido no XD em {diff:N2} €."
                );
            }
            else if (diff < 0)
            {
                discrepancies.Add(
                    $"Emitido no XD valor superior ao registado no GabineteFlow em {Math.Abs(diff):N2} €."
                );
            }
        }
        else
        {
            discrepancies.Add(
                scopeVerified
                    ? "A ligação ao XD não está ativa ou não foi possível obter os totais emitidos."
                    : "Reconciliação indisponível: não foi possível confirmar o âmbito do XD para este gabinete."
            );
        }

        return new CashReconciliationReport(
            summary.Date,
            summary,
            xdConnected,
            xdTotal,
            xdTotals,
            diff,
            discrepancies,
            xdEmployeeTotals
        );
    }

    public async Task<BlindCashCloseResult> PerformBlindCashCloseAsync(
        ClinicContext context,
        BlindCashCloseRequest request,
        CancellationToken ct
    )
    {
        CashRegisterCalculator.ValidateBlindCloseRequest(request);
        // Totals are read and the closure is saved inside one CashDayLock transaction;
        // external XD reconciliation runs only after commit so no lock/transaction spans MySQL I/O.
        var (closure, summary) = await cash.CloseCashDayAsync(
            context,
            request,
            clock.GetUtcNow(),
            CashClosureAlreadyClosed,
            ct
        );
        var recon = await ReconcileWithXdAsync(summary, ct);
        return ClosureResult(closure, recon);
    }

    public async Task<BlindCashCloseResult?> GetCashClosureAsync(
        Guid clinic,
        string date,
        CancellationToken ct
    )
    {
        var day = await ClosureDayAsync(clinic, date, ct);
        var closure = await cash.GetOpenCashClosureAsync(clinic, day, ct);
        return closure is null
            ? null
            : ClosureResult(closure, await GetCashReconciliationAsync(clinic, date, ct));
    }

    public async Task ReopenCashClosureAsync(
        ClinicContext context,
        string date,
        ReopenCashClosure request,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            throw new DomainException("Indique o motivo da reabertura.");
        }

        var day = await ClosureDayAsync(context.ClinicId, date, ct);
        await cash.ReopenCashClosureAsync(context, day, request.Reason.Trim(), clock.GetUtcNow(), ct);
    }

    private async Task<DateOnly> ClosureDayAsync(Guid clinic, string date, CancellationToken ct)
    {
        var ws = await workspace.GetWorkspaceAsync(clinic, ct);
        return CashDate(date, TimeZoneInfo.FindSystemTimeZoneById(ws.TimeZone));
    }

    // Always the saved figures, even if movements changed afterwards; the reconciliation is today's reading.
    private static BlindCashCloseResult ClosureResult(CashClosure x, CashReconciliationReport reconciliation)
    {
        var counted = x.CountedCash + x.CountedCard + x.CountedMbWay;
        var expected = x.ExpectedCash + x.ExpectedCard + x.ExpectedMbWay;
        return new BlindCashCloseResult(
            x.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            x.ClosedBy,
            x.ClosedAt,
            x.CountedCash,
            x.CountedCard,
            x.CountedMbWay,
            counted,
            x.ExpectedCash,
            x.ExpectedCard,
            x.ExpectedMbWay,
            expected,
            x.CountedCash - x.ExpectedCash,
            counted - expected,
            x.Status,
            x.Notes,
            reconciliation
        );
    }

    public async Task<ActivityReport> GetActivityReportAsync(
        Guid clinic,
        string from,
        string to,
        CancellationToken ct
    )
    {
        var start = AppointmentApplication.ParseInstant(from);
        var end = AppointmentApplication.ParseInstant(to);
        if (end <= start || end - start > TimeSpan.FromDays(32))
        {
            throw new DomainException("Indique um intervalo positivo até 32 dias.");
        }

        var result = await reports.GetActivityReportAsync(clinic, start, end, ct);
        return result with { From = from, To = to };
    }
}
