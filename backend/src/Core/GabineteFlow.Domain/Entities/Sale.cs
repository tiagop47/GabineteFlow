using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

/// <summary>
///     A till sale. Prices come from the articles, never from the client. This is an operational record and
///     not a tax document: invoices belong to certified software.
/// </summary>
public sealed class Sale : ClinicEntity
{
    public const int MaxLines = 100;
    public const decimal MaxTotal = 999999.99m;
    public const int MaxVoidReasonLength = 500;
    public const int MaxIdempotencyKeyLength = 64;

    private readonly List<SaleLine> lines = [];

    private Sale() { }

    private Sale(Guid clinicId)
        : base(clinicId) { }

    public Guid? PatientId { get; private set; }
    public Patient? Patient { get; private set; }
    public PaymentMethod Method { get; private set; }
    public decimal Total { get; private set; }
    public string CreatedBy { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
    public string IdempotencyKey { get; private set; } = "";
    public DateTimeOffset? VoidedAt { get; private set; }
    public string? VoidedBy { get; private set; }
    public string? VoidReason { get; private set; }
    public IReadOnlyList<SaleLine> Lines => lines;
    public string Reference => ReferenceOf(Id);

    public static Sale Create(
        Guid clinicId,
        IReadOnlyCollection<(Article Article, int Quantity)> items,
        PaymentMethod method,
        Guid? patientId,
        string createdBy,
        DateTimeOffset createdAt,
        string idempotencyKey
    )
    {
        if (!Enum.IsDefined(method))
        {
            throw new DomainException("Método de pagamento inválido.");
        }

        // Each entry is checked before merging: a negative one must not offset a positive one.
        if (items.Any(x => x.Quantity is < 1 or > SaleLine.MaxQuantity))
        {
            throw new DomainException($"A quantidade deve estar entre 1 e {SaleLine.MaxQuantity}.");
        }

        var merged = items
            .GroupBy(x => x.Article.Id)
            .Select(g => (g.First().Article, Quantity: g.Sum(x => x.Quantity)))
            .ToList();
        if (merged.Count is 0 or > MaxLines)
        {
            throw new DomainException($"Uma venda tem de ter entre 1 e {MaxLines} artigos.");
        }

        var sale = new Sale(clinicId)
        {
            Method = method,
            PatientId = patientId,
            CreatedBy = Rules.Text(createdBy, 450, "Operador"),
            CreatedAt = createdAt.ToUniversalTime(),
            IdempotencyKey = Rules.Text(idempotencyKey, MaxIdempotencyKeyLength, "Idempotency-Key"),
        };
        foreach (var (article, quantity) in merged)
        {
            if (article.ClinicId != clinicId)
            {
                throw new NotFoundException();
            }

            if (!article.Sellable)
            {
                throw new ConflictException($"O artigo «{article.Name}» não está disponível para venda.");
            }

            sale.lines.Add(new SaleLine(clinicId, sale.Id, article, quantity));
        }

        sale.Total = sale.lines.Sum(x => x.LineTotal);
        if (sale.Total > MaxTotal)
        {
            throw new DomainException($"O total de uma venda não pode ultrapassar {MaxTotal:0.00} €.");
        }

        return sale;
    }

    /// <summary>A short label for the till and the printed slip; deliberately not a tax series.</summary>
    public static string ReferenceOf(Guid id)
    {
        return id.ToString("N")[..8].ToUpperInvariant();
    }

    /// <summary>A sale is voided, never deleted; the money goes back through its own cash movement.</summary>
    public void Void(string actor, string reason, DateTimeOffset at)
    {
        if (VoidedAt.HasValue)
        {
            throw new ConflictException("Esta venda já foi anulada.");
        }

        VoidedBy = Rules.Text(actor, 450, "Operador");
        VoidReason = Rules.Text(reason, MaxVoidReasonLength, "Motivo");
        VoidedAt = at.ToUniversalTime();
    }
}
