namespace GabineteFlow.Application.Dtos;

public sealed record PublicPortalEquipmentService(Guid Id, string Name, int DurationMinutes);

public sealed record PatientPortalEquipmentItem(
    Guid Id,
    string Name,
    string? PublicDescription,
    bool InMaintenance,
    string? ImageUrl,
    decimal? UtilizationPercent,
    string DemandLevel,
    string PeriodLabel,
    IReadOnlyList<PublicPortalEquipmentService> Services
);

public sealed record PatientPortalEquipmentResponse(
    IReadOnlyList<PatientPortalEquipmentItem> Items,
    DateTimeOffset GeneratedAt
);
