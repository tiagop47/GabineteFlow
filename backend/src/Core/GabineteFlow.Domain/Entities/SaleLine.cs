using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

/// <summary>A copy of what was sold: later changes to the article never rewrite a past sale.</summary>
public sealed class SaleLine : ClinicEntity
{
    public const int MaxQuantity = 999;

    private SaleLine() { }

    internal SaleLine(Guid clinicId, Guid saleId, Article article, int quantity)
        : base(clinicId)
    {
        if (quantity is < 1 or > MaxQuantity)
        {
            throw new DomainException($"A quantidade deve estar entre 1 e {MaxQuantity}.");
        }

        SaleId = saleId;
        ArticleId = article.Id;
        Code = article.Code;
        Name = article.Name;
        Quantity = quantity;
        UnitPrice = article.Price;
        TaxRate = article.TaxRate;
        LineTotal = quantity * article.Price;
    }

    public Guid SaleId { get; private set; }
    public Guid ArticleId { get; private set; }
    public string? Code { get; private set; }
    public string Name { get; private set; } = "";
    public int Quantity { get; private set; }
    public decimal UnitPrice { get; private set; }
    public decimal TaxRate { get; private set; }
    public decimal LineTotal { get; private set; }
}
