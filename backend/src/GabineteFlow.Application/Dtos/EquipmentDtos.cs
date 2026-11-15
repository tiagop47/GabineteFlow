namespace GabineteFlow.Application.Dtos;

public sealed record EquipmentView(Guid Id, string Name, bool Active, int Version);

public sealed record CreateEquipment(string Name);

public sealed record UpdateEquipment(string Name, bool Active, int Version);
