namespace GabineteFlow.Application.Dtos;

public sealed record SessionView(
    string Id,
    string? Name,
    IReadOnlyList<string> Roles,
    Guid ClinicId,
    string ClinicName,
    string TimeZone
);
