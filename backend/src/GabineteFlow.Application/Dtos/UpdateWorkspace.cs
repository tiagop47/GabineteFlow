namespace GabineteFlow.Application.Dtos;

public sealed record UpdateWorkspace(
    string Name,
    string TimeZone,
    string OriginalName,
    string OriginalTimeZone,
    int? TicketWidthMm = null,
    int? OriginalTicketWidthMm = null,
    int? Version = null
);
