namespace GabineteFlow.Application.Dtos;

public sealed record UpdateWorkspace(
    string Name,
    string TimeZone,
    string OriginalName,
    string OriginalTimeZone
);
