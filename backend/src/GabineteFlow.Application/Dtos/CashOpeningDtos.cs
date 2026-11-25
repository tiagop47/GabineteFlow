namespace GabineteFlow.Application.Dtos;

public sealed record OpenCashRegister(decimal Amount, DateOnly Date);

/// <param name="Opened">Also true when a float was registered by hand, which must not be counted twice.</param>
/// <param name="SuggestedAmount">What was counted at the last close, if there was one.</param>
/// <param name="MovementsSinceLastClose">Cash moved on days never closed, so the suggestion may be out of date.</param>
public sealed record CashOpeningStatus(
    DateOnly Date,
    bool Opened,
    decimal? OpenedAmount,
    decimal? SuggestedAmount,
    decimal? Difference,
    DateOnly? LastCloseDate,
    bool MovementsSinceLastClose,
    DateOnly? CurrentDate = null
);
