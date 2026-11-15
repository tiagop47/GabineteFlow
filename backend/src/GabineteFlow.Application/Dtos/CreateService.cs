namespace GabineteFlow.Application.Dtos;

public sealed record CreateService(
    string Name,
    int DurationMinutes,
    decimal Price,
    Guid? TypeId = null,
    Guid? EquipmentId = null
);
