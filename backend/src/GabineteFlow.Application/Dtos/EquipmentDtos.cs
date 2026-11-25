namespace GabineteFlow.Application.Dtos;

public sealed record EquipmentView(
    Guid Id,
    string Name,
    bool Active,
    int Version,
    bool Published = false,
    string? PublicDescription = null,
    bool InMaintenance = false,
    int CleanupMinutes = 0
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
