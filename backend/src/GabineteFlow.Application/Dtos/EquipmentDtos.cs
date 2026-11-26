using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Dtos;

public sealed record EquipmentView(
    Guid Id,
    string Name,
    bool Active,
    int Version,
    bool Published = false,
    string? PublicDescription = null,
    bool InMaintenance = false,
    int CleanupMinutes = 0,
    bool HasPublishedPhoto = false
);

public sealed record CreateEquipment(
    string Name,
    bool Published = false,
    string? PublicDescription = null,
    bool InMaintenance = false,
    int CleanupMinutes = 0
);

public sealed record UpdateEquipment(string Name, bool Active, int Version)
{
    public int? CleanupMinutes { get; init; }

    // Omitted keeps the current value, so older clients cannot unpublish or clear it by accident.
    private bool? published;
    public bool? Published
    {
        get => published;
        init
        {
            published = value;
            PublishedSpecified = true;
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool PublishedSpecified { get; private init; }

    private string? publicDescription;
    public string? PublicDescription
    {
        get => publicDescription;
        init
        {
            publicDescription = value;
            PublicDescriptionSpecified = true;
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool PublicDescriptionSpecified { get; private init; }

    // Omitted keeps the current flag, so unrelated edits never clear an ongoing maintenance.
    private bool? inMaintenance;
    public bool? InMaintenance
    {
        get => inMaintenance;
        init
        {
            inMaintenance = value;
            InMaintenanceSpecified = true;
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool InMaintenanceSpecified { get; private init; }
}

public sealed record EquipmentUtilizationReport(
    string Period,
    DateOnly FromDate,
    DateOnly ToDate,
    string TimeZone,
    IReadOnlyList<EquipmentUtilizationItem> Items
);

public sealed record EquipmentUtilizationItem(
    Guid Id,
    string Name,
    bool Active,
    bool InMaintenance,
    bool Published,
    string? PublicDescription,
    int Version,
    int CompletedSessions,
    int ScheduledSessions,
    double BookedHours,
    double AvailableHours,
    double? UtilizationPercent,
    DateTimeOffset? NextAppointmentStartsAtUtc,
    int FutureScheduledCount,
    int CleanupMinutes = 0
);

public enum EquipmentBoardStatus
{
    Free,
    InSession,
    Cleaning,
    Maintenance,
    Inactive,
}

/// <summary>Staff-only session on the machine board. The patient name is withheld from employees
/// who may not see that colleague's clients; for them the appointment id and service name are
/// withheld too, leaving only the occupation (times, duration, status).</summary>
public sealed record EquipmentBoardSession(
    Guid? AppointmentId,
    DateTimeOffset StartsAtUtc,
    DateTimeOffset EndsAtUtc,
    DateTimeOffset BusyUntilUtc,
    string? PatientName,
    string? ServiceName,
    int DurationMinutes,
    AppointmentStatus Status
);

public sealed record EquipmentBoardItem(
    Guid Id,
    string Name,
    string? ImageUrl,
    bool Active,
    bool InMaintenance,
    int CleanupMinutes,
    EquipmentBoardStatus Status,
    DateTimeOffset? CurrentEndsAtUtc,
    DateTimeOffset? BusyUntilUtc,
    DateTimeOffset? NextFreeStartsAtUtc,
    Guid? NextFreeServiceId,
    string? NextFreeServiceName,
    int? NextFreeDurationMinutes,
    Guid? NextFreePractitionerId,
    IReadOnlyList<EquipmentBoardSession> Sessions
);

/// <summary>Server-computed state of the clinic's machines; clients only offset the countdowns by elapsed time.</summary>
public sealed record EquipmentBoard(
    DateOnly Date,
    string TimeZone,
    DateTimeOffset NowUtc,
    IReadOnlyList<EquipmentBoardItem> Items
);

public sealed record EquipmentBoardMachineRow(
    Guid Id,
    string Name,
    bool Active,
    bool InMaintenance,
    int CleanupMinutes,
    string? ImageUrl,
    Guid? ShortestServiceId,
    string? ShortestServiceName,
    int? ShortestServiceMinutes
);

public sealed record EquipmentBoardSessionRow(
    Guid AppointmentId,
    Guid EquipmentId,
    Guid PractitionerId,
    DateTimeOffset StartsAtUtc,
    DateTimeOffset EndsAtUtc,
    DateTimeOffset BusyUntilUtc,
    string PatientName,
    string ServiceName,
    AppointmentStatus Status
);

public sealed record EquipmentBoardData(
    IReadOnlyList<EquipmentBoardMachineRow> Machines,
    IReadOnlyList<EquipmentBoardSessionRow> Sessions,
    IReadOnlyList<Guid> PractitionerIds
);
