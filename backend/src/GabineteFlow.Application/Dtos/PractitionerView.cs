namespace GabineteFlow.Application.Dtos;

public sealed record PractitionerView(
    Guid Id,
    Guid ClinicId,
    string Name,
    bool Active,
    Guid? TypeId = null,
    int Version = 1
);
