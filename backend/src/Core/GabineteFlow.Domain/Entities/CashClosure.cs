using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

/// <summary>The blind count of one clinic's day. One stands per day; a reopened one stays as history.</summary>
public sealed class CashClosure : ClinicEntity
{
    public const int MaxReasonLength = 500;

    private CashClosure() { }

    public CashClosure(
        Guid clinicId,
        DateOnly date,
        string closedBy,
        DateTimeOffset closedAt,
        decimal countedCash,
        decimal countedCard,
        decimal countedMbWay,
        decimal expectedCash,
        decimal expectedCard,
        decimal expectedMbWay,
        string status,
        string? notes
    )
        : base(clinicId)
    {
        Date = date;
        ClosedBy = Rules.Text(closedBy, 450, "Operador");
        ClosedAt = closedAt.ToUniversalTime();
        CountedCash = countedCash;
        CountedCard = countedCard;
        CountedMbWay = countedMbWay;
        ExpectedCash = expectedCash;
        ExpectedCard = expectedCard;
        ExpectedMbWay = expectedMbWay;
        Status = Rules.Text(status, 20, "Estado");
        Notes = Rules.Optional(notes, 1000, "Observações");
    }

    public DateOnly Date { get; private set; }
    public string ClosedBy { get; private set; } = "";
    public DateTimeOffset ClosedAt { get; private set; }
    public decimal CountedCash { get; private set; }
    public decimal CountedCard { get; private set; }
    public decimal CountedMbWay { get; private set; }
    public decimal ExpectedCash { get; private set; }
    public decimal ExpectedCard { get; private set; }
    public decimal ExpectedMbWay { get; private set; }
    public string Status { get; private set; } = "";
    public string? Notes { get; private set; }
    public DateTimeOffset? ReopenedAt { get; private set; }
    public string? ReopenedBy { get; private set; }
    public string? ReopenReason { get; private set; }

    public void Reopen(string actor, string reason, DateTimeOffset at)
    {
        if (ReopenedAt.HasValue)
        {
            throw new ConflictException("Este fecho de caixa já foi reaberto.");
        }

        ReopenedBy = Rules.Text(actor, 450, "Operador");
        ReopenReason = Rules.Text(reason, MaxReasonLength, "Motivo");
        ReopenedAt = at.ToUniversalTime();
    }
}
