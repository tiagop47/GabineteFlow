namespace GabineteFlow.Application.Dtos;

public sealed record ServiceView(
    Guid Id,
    Guid ClinicId,
    string Name,
    int DurationMinutes,
    decimal Price,
    bool Active
);
