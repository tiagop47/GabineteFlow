namespace GabineteFlow.Application.Dtos;

/// <summary>An XD customer with at least one non-cancelled sales invoice (FT, FR, FS) on that XD local day.</summary>
public sealed record XdBilledDay(string CustomerKey, DateOnly Date);
