namespace GabineteFlow.Application.Dtos;

public sealed record WorkspaceView(Guid Id, string Name, string TimeZone, int TicketWidthMm = 80);
