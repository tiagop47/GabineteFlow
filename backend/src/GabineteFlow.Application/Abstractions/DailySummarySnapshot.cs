using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Abstractions;

/// <summary>Raw rows behind <see cref="Dtos.DailySummaryReport"/>, read in one RepeatableRead snapshot.</summary>
public sealed record DailySummaryMovementRow(
    Guid Id,
    Guid? AppointmentId,
    Guid? PatientId,
    string? PatientName,
    Guid? SaleId,
    CashMovementType Type,
    decimal Amount,
    string Description,
    DateTimeOffset CreatedAt
);

public sealed record DailySummarySaleLine(
    Guid Id,
    string Name,
    int Quantity,
    decimal LineTotal,
    bool IsPackSession
);

public sealed record DailySummarySale(Guid Id, IReadOnlyList<DailySummarySaleLine> Lines);

/// <summary>Appointment referenced by a session movement; carries the patient when the movement does not.</summary>
public sealed record DailySummaryAppointment(
    Guid Id,
    string ServiceName,
    Guid PatientId,
    string? PatientName
);

public sealed record DailySummarySnapshot(
    IReadOnlyList<DailySummaryMovementRow> Movements,
    IReadOnlyList<DailySummarySale> Sales,
    IReadOnlyList<DailySummaryAppointment> Appointments,
    int ConsumedPackSessions
);
