using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Tests;

public sealed class SaleRulesTests
{
    private static readonly Guid Clinic = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private static Article Item(decimal price = 10m, decimal tax = 23m, Guid? clinic = null)
    {
        return new Article(clinic ?? Clinic, "Creme", price, tax, ArticleKind.Product);
    }

    private static Article XdItem(decimal price = 10m, bool discontinued = false)
    {
        return Article.FromXd(
            Clinic,
            "SM58",
            "Creme XD",
            price,
            23m,
            ArticleKind.Product,
            null,
            discontinued
        );
    }

    private static Sale Sell(params (Article, int)[] items)
    {
        return Sale.Create(Clinic, items, PaymentMethod.Cash, null, "actor", Now, "key-1");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1000000)]
    [InlineData(1.234)]
    public void Article_refuses_invalid_prices(double price)
    {
        Assert.Throws<DomainException>(() => Item((decimal)price));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(100.01)]
    [InlineData(23.123)]
    public void Article_refuses_invalid_tax_rates(double rate)
    {
        Assert.Throws<DomainException>(() => Item(tax: (decimal)rate));
    }

    [Fact]
    public void Article_refuses_an_unknown_kind()
    {
        Assert.Throws<DomainException>(() => new Article(Clinic, "Creme", 1m, 23m, (ArticleKind)99));
    }

    [Fact]
    public void An_imported_article_can_only_change_through_the_xd()
    {
        var article = XdItem();
        Assert.Throws<ConflictException>(() =>
            article.Update("Outro", 1m, 6m, ArticleKind.Service, null, null)
        );
        Assert.True(article.SyncFromXd("Outro", 12m, 6m, ArticleKind.Service, null, false));
        Assert.Equal(("Outro", 12m, 6m), (article.Name, article.Price, article.TaxRate));
        Assert.Equal(2, article.Version);
        Assert.Equal("SM58", article.Code);
    }

    [Fact]
    public void An_unchanged_import_does_not_touch_the_article()
    {
        var article = XdItem();
        Assert.False(article.SyncFromXd("Creme XD", 10m, 23m, ArticleKind.Product, null, false));
        Assert.Equal(1, article.Version);
    }

    [Fact]
    public void Importing_never_brings_back_an_article_the_clinic_stopped_offering()
    {
        var article = XdItem();
        article.SetActive(false);
        article.SyncFromXd("Creme XD", 11m, 23m, ArticleKind.Product, null, false);
        Assert.False(article.Sellable);
    }

    [Fact]
    public void Only_active_priced_articles_not_discontinued_can_be_sold()
    {
        Assert.True(Item().Sellable);
        Assert.False(Item(0m).Sellable);
        Assert.False(XdItem(discontinued: true).Sellable);
        var inactive = Item();
        inactive.SetActive(false);
        Assert.False(inactive.Sellable);
        Assert.Throws<ConflictException>(() => Sell((inactive, 1)));
        Assert.Throws<ConflictException>(() => Sell((Item(0m), 1)));
    }

    [Fact]
    public void Sale_total_comes_from_article_prices_and_repeated_articles_are_merged()
    {
        var cream = Item(10.50m);
        var mask = Item(3m, 6m);
        var sale = Sell((cream, 1), (mask, 2), (cream, 2));
        Assert.Equal(37.50m, sale.Total);
        Assert.Equal(2, sale.Lines.Count);
        Assert.Equal(3, sale.Lines.Single(x => x.ArticleId == cream.Id).Quantity);
        Assert.All(sale.Lines, line => Assert.Equal(sale.Id, line.SaleId));
    }

    [Fact]
    public void A_past_sale_keeps_what_was_sold_after_the_article_changes()
    {
        var article = Item(10m);
        var sale = Sell((article, 1));
        article.Update("Novo nome", 99m, 6m, ArticleKind.Product, null, null);
        var line = Assert.Single(sale.Lines);
        Assert.Equal(("Creme", 10m, 23m), (line.Name, line.UnitPrice, line.TaxRate));
        Assert.Equal(10m, sale.Total);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1000)]
    public void Sale_refuses_invalid_quantities(int quantity)
    {
        Assert.Throws<DomainException>(() => Sell((Item(), quantity)));
    }

    [Fact]
    public void A_negative_entry_cannot_offset_a_positive_one()
    {
        var article = Item();
        Assert.Throws<DomainException>(() => Sell((article, 2), (article, -1)));
    }

    [Fact]
    public void Merged_quantities_cannot_pass_the_limit()
    {
        var article = Item();
        Assert.Throws<DomainException>(() => Sell((article, 600), (article, 400)));
    }

    [Fact]
    public void Sale_refuses_no_items_too_many_items_and_excessive_totals()
    {
        Assert.Throws<DomainException>(() => Sell());
        var many = Enumerable.Range(0, Sale.MaxLines + 1).Select(_ => (Item(), 1)).ToArray();
        Assert.Throws<DomainException>(() => Sell(many));
        Assert.Throws<DomainException>(() => Sell((Item(999999m), 2)));
    }

    [Fact]
    public void Sale_refuses_articles_of_another_clinic()
    {
        Assert.Throws<NotFoundException>(() => Sell((Item(clinic: Guid.NewGuid()), 1)));
    }

    [Fact]
    public void Sale_refuses_an_unknown_payment_method()
    {
        Assert.Throws<DomainException>(() =>
            Sale.Create(Clinic, [(Item(), 1)], (PaymentMethod)99, null, "actor", Now, "key")
        );
    }

    [Fact]
    public void A_sale_is_voided_once_with_a_reason()
    {
        var sale = Sell((Item(), 1));
        Assert.Throws<DomainException>(() => sale.Void("admin", " ", Now));
        Assert.Null(sale.VoidedAt);
        sale.Void("admin", "Engano", Now);
        Assert.Equal(("admin", "Engano", Now), (sale.VoidedBy, sale.VoidReason, sale.VoidedAt));
        Assert.Throws<ConflictException>(() => sale.Void("admin", "Outra vez", Now));
    }

    [Fact]
    public void A_family_cannot_end_up_inside_itself()
    {
        var root = new ArticleFamily(Clinic, "Raiz");
        var child = new ArticleFamily(Clinic, "Filha");
        var parents = new Dictionary<Guid, Guid?> { [root.Id] = null, [child.Id] = root.Id };
        Assert.Throws<DomainException>(() => root.MoveTo(root.Id, parents));
        Assert.Throws<DomainException>(() => root.MoveTo(child.Id, parents));
        Assert.Throws<NotFoundException>(() => root.MoveTo(Guid.NewGuid(), parents));
        child.MoveTo(root.Id, parents);
        Assert.Equal(root.Id, child.ParentId);
    }

    [Fact]
    public void Families_have_a_depth_limit()
    {
        var parents = new Dictionary<Guid, Guid?>();
        Guid? parent = null;
        for (var i = 0; i < ArticleFamily.MaxDepth; i++)
        {
            var id = Guid.NewGuid();
            parents[id] = parent;
            parent = id;
        }

        var family = new ArticleFamily(Clinic, "Funda");
        parents[family.Id] = null;
        Assert.Throws<DomainException>(() => family.MoveTo(parent, parents));
    }

    [Fact]
    public void Moving_a_family_counts_its_subfamilies_towards_the_depth_limit()
    {
        var top = new ArticleFamily(Clinic, "Topo");
        var moved = new ArticleFamily(Clinic, "Movida");
        var parents = new Dictionary<Guid, Guid?> { [top.Id] = null, [moved.Id] = null };
        var parent = top.Id;
        for (var i = 1; i < ArticleFamily.MaxDepth - 1; i++)
        {
            var id = Guid.NewGuid();
            parents[id] = parent;
            parent = id;
        }

        parents[Guid.NewGuid()] = moved.Id;
        Assert.Throws<DomainException>(() => moved.MoveTo(parent, parents));
        Assert.Null(moved.ParentId);
        Assert.Equal(1, moved.Version);
    }

    [Fact]
    public void An_imported_family_can_only_change_through_the_xd()
    {
        var family = ArticleFamily.FromXd(Clinic, 7, "Produtos");
        Assert.Throws<ConflictException>(() => family.Update("Outra", 1));
        Assert.Throws<ConflictException>(() => family.Deactivate());
        family.SyncFromXd("Outra", true);
        Assert.Equal("Outra", family.Name);
    }
}
