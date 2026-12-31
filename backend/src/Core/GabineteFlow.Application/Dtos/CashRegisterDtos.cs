using System.Text.Json.Serialization;
using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Dtos;

public sealed record CreateCashMovement(
    Guid? AppointmentId,
    Guid? PatientId,
    CashMovementType Type,
    PaymentMethod Method,
    decimal Amount,
    string Description
);

public sealed record CashMovementView(
    Guid Id,
    Guid? AppointmentId,
    Guid? PatientId,
    string? PatientName,
    CashMovementType Type,
    PaymentMethod Method,
    decimal Amount,
    string Description,
    DateTimeOffset CreatedAt,
    string CreatedBy,
    Guid? SaleId = null,
    DateOnly? CashDate = null,
    string? Notice = null,
    [property: JsonIgnore] FiscalChannel FiscalChannel = FiscalChannel.SemDocumento,
    Guid? GiftVoucherId = null
);

public sealed record CreatedCashMovement(CashMovementView Movement, bool Replayed);

public sealed record CashRegisterSummary(
    string Date,
    decimal TotalCashIncome,
    decimal TotalCardIncome,
    decimal TotalMbWayIncome,
    decimal TotalBankTransferIncome,
    decimal TotalOtherIncome,
    decimal TotalIncome,
    decimal TotalFloat,
    decimal TotalExpense,
    decimal TotalWithdrawal,
    decimal ExpectedCashDrawer,
    IReadOnlyList<CashMovementView> Movements
);

public sealed record XdMethodTotal(string MethodName, decimal Total);

public sealed record CashReconciliationReport(
    string Date,
    CashRegisterSummary GabineteSummary,
    bool XdConnected,
    decimal XdTotal,
    IReadOnlyList<XdMethodTotal> XdTotalsByMethod,
    decimal Difference,
    IReadOnlyList<string> Discrepancies,
    IReadOnlyList<XdEmployeeDailyTotal>? XdTotalsByEmployee = null
);
