namespace GabineteFlow.Application.Dtos;

public sealed record ServiceView(
    Guid Id,
    Guid ClinicId,
    string Name,
    int DurationMinutes,
    decimal Price,
    bool Active,
    Guid? TypeId = null,
    int Version = 1,
    Guid? EquipmentId = null,
    string? Description = null,
    bool OccupiesPractitioner = true
);
