namespace GabineteFlow.Application.Dtos;

public sealed record BlindCashCloseRequest(
    string Date,
    decimal CountedCash,
    decimal CountedCard,
    decimal CountedMbWay,
    string? Notes
);

public sealed record ReopenCashClosure(string Reason);

public sealed record BlindCashCloseResult(
    string Date,
    string ClosedBy,
    DateTimeOffset ClosedAt,
    decimal CountedCash,
    decimal CountedCard,
    decimal CountedMbWay,
    decimal TotalCounted,
    decimal ExpectedCash,
    decimal ExpectedCard,
    decimal ExpectedMbWay,
    decimal ExpectedTotal,
    decimal CashDifference,
    decimal TotalDifference,
    string Status, // "Exato", "Quebra", "Sobra", "Divergente"
    string? Notes,
    CashReconciliationReport Reconciliation
);

public sealed record PractitionerActivity(
    Guid PractitionerId,
    string PractitionerName,
    int TotalAppointments,
    int CompletedAppointments,
    int CancelledAppointments,
    int NoShowAppointments,
    decimal CompletedRevenue,
    decimal ExpectedRevenue
);

public sealed record ServiceActivity(
    Guid ServiceId,
    string ServiceName,
    int TotalAppointments,
    int CompletedAppointments,
    decimal CompletedRevenue,
    decimal ExpectedRevenue
);

public sealed record ActivityReport(
    string From,
    string To,
    int TotalAppointments,
    int CompletedAppointments,
    int CancelledAppointments,
    int NoShowAppointments,
    decimal TotalExpectedRevenue,
    decimal TotalCompletedRevenue,
    double AttendanceRatePercent,
    IReadOnlyList<PractitionerActivity> ByPractitioner,
    IReadOnlyList<ServiceActivity> ByService
);

public sealed record DailySummaryRevenue(decimal Articles, decimal Sessions, decimal Other, decimal Total);

public sealed record DailySummarySessions(int Individual, int Pack, int Total);

public sealed record DailySummaryLine(string Description, int Quantity, decimal Amount);

public sealed record DailySummaryClient(
    Guid? PatientId,
    string PatientName,
    IReadOnlyList<DailySummaryLine> Lines,
    decimal Total
);

/// <summary>
///     Daily close for the leader: cash-day money split by origin, sessions paid that day
///     and the same money grouped per client. Revenue.Total equals CashRegisterSummary.TotalIncome.
/// </summary>
public sealed record DailySummaryReport(
    string Date,
    DailySummaryRevenue Revenue,
    DailySummarySessions Sessions,
    IReadOnlyList<DailySummaryClient> ByClient
);
