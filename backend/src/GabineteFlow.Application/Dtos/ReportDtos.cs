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
