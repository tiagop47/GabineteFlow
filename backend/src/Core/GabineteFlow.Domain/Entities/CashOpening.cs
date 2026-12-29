namespace GabineteFlow.Domain.Entities;

/// <summary>
///     The float a clinic's day starts with, confirmed by a person. One per day: the suggestion is what was
///     counted at the last close, and keeping it shows whether cash moved while the till was closed.
/// </summary>
public sealed class CashOpening : ClinicEntity
{
    private CashOpening() { }

    public CashOpening(
        Guid clinicId,
        DateOnly date,
        decimal amount,
        decimal? suggestedAmount,
        string openedBy,
        DateTimeOffset openedAt
    )
        : base(clinicId)
    {
        Rules.Price(amount);
        Date = date;
        Amount = amount;
        SuggestedAmount = suggestedAmount;
        OpenedBy = Rules.Text(openedBy, 450, "Operador");
        OpenedAt = openedAt.ToUniversalTime();
    }

    public DateOnly Date { get; private set; }
    public decimal Amount { get; private set; }
    public decimal? SuggestedAmount { get; private set; }
    public string OpenedBy { get; private set; } = "";
    public DateTimeOffset OpenedAt { get; private set; }

    public decimal? Difference => SuggestedAmount is null ? null : Amount - SuggestedAmount;
}
