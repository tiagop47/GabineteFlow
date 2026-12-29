using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

/// <summary>
///     Something sold at the till. The price includes VAT. An article imported from the XD follows the XD
///     for its commercial data; the clinic only chooses whether to offer it. Articles are deactivated, never
///     deleted: sales keep their own copy of what was sold.
/// </summary>
public sealed class Article : ClinicEntity
{
    public const int MaxNameLength = 200;
    public const int MaxCodeLength = 25;

    private Article() { }

    public Article(
        Guid clinicId,
        string name,
        decimal price,
        decimal taxRate,
        ArticleKind kind,
        Guid? familyId = null,
        string? code = null
    )
        : base(clinicId)
    {
        Apply(name, price, taxRate, kind, familyId, code);
    }

    public int Version { get; private set; } = 1;
    public string? Code { get; private set; }
    public string Name { get; private set; } = "";
    public ArticleKind Kind { get; private set; }
    public decimal Price { get; private set; }
    public decimal TaxRate { get; private set; }
    public Guid? FamilyId { get; private set; }
    public bool Active { get; private set; } = true;
    public string? XdItemKey { get; private set; }
    public bool DiscontinuedInXd { get; private set; }

    /// <summary>A zero price means "not priced yet", never "free": gifts need an explicit decision.</summary>
    public bool Sellable => Active && !DiscontinuedInXd && Price > 0;

    public static Article FromXd(
        Guid clinicId,
        string xdItemKey,
        string name,
        decimal price,
        decimal taxRate,
        ArticleKind kind,
        Guid? familyId,
        bool discontinued
    )
    {
        var key = Rules.Text(xdItemKey, MaxCodeLength, "Referência XD");
        return new Article(clinicId, name, price, taxRate, kind, familyId, key)
        {
            XdItemKey = key,
            DiscontinuedInXd = discontinued,
        };
    }

    public void Update(
        string name,
        decimal price,
        decimal taxRate,
        ArticleKind kind,
        Guid? familyId,
        string? code
    )
    {
        if (XdItemKey is not null)
        {
            throw new ConflictException("Este artigo vem do XD: altere-o no XD.");
        }

        Apply(name, price, taxRate, kind, familyId, code);
        Version++;
    }

    /// <returns>Whether anything changed, so an unchanged import writes nothing.</returns>
    public bool SyncFromXd(
        string name,
        decimal price,
        decimal taxRate,
        ArticleKind kind,
        Guid? familyId,
        bool discontinued
    )
    {
        var before = (Name, Price, TaxRate, Kind, FamilyId, DiscontinuedInXd);
        Apply(name, price, taxRate, kind, familyId, Code);
        DiscontinuedInXd = discontinued;
        if (before == (Name, Price, TaxRate, Kind, FamilyId, DiscontinuedInXd))
        {
            return false;
        }

        Version++;
        return true;
    }

    public void SetActive(bool active)
    {
        if (Active == active)
        {
            return;
        }

        Active = active;
        Version++;
    }

    private void Apply(
        string name,
        decimal price,
        decimal taxRate,
        ArticleKind kind,
        Guid? familyId,
        string? code
    )
    {
        if (!Enum.IsDefined(kind))
        {
            throw new DomainException("Indique se o artigo é um produto ou um serviço.");
        }

        Rules.Price(price);
        Rules.TaxRate(taxRate);
        Name = Rules.Text(name, MaxNameLength, "Artigo");
        Code = Rules.Optional(code, MaxCodeLength, "Código");
        Price = price;
        TaxRate = taxRate;
        Kind = kind;
        FamilyId = familyId;
    }
}
