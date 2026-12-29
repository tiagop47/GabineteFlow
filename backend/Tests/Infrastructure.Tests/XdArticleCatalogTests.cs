using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;

namespace GabineteFlow.Infrastructure.Tests;

public sealed class XdArticleCatalogTests
{
    private static XdArticleRow Item(
        string key = "A",
        int? family = 2,
        decimal? price = 20m,
        decimal? tax = 23m,
        int type = 0,
        string? name = "Artigo"
    )
    {
        return new XdArticleRow(key, name, price, tax, type, family, false);
    }

    private static readonly XdFamilyRow[] Families =
    [
        new(1, "Serviços", 0, 3, true),
        new(2, "Estética", 1, 4, true),
        new(3, "Produtos", 0, 0, false),
    ];

    [Fact]
    public void Maps_vat_inclusive_prices_and_service_kind_from_the_root_family()
    {
        var connection = Guid.NewGuid();
        var result = XdArticleCatalogMapper.Map(
            connection,
            Families,
            [Item(price: 20.005m), Item("B", 3), Item("C", null, 0m)]
        );
        Assert.Equal(connection, result.ConnectionId);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(20.01m, result.Articles[0].Price);
        Assert.Equal(23m, result.Articles[0].TaxRate);
        Assert.Equal(ArticleKind.Service, result.Articles[0].Kind);
        Assert.Equal(ArticleKind.Product, result.Articles[1].Kind);
        Assert.Equal(0m, result.Articles[2].Price);
        Assert.Equal((1, 4), (result.Families[1].ParentId, result.Families[1].SortOrder));
        Assert.False(result.Families[2].Active);
    }

    [Fact]
    public void Invalid_rows_are_counted_without_mistaking_present_items_for_missing_items()
    {
        var rows = new[]
        {
            Item("no-tax", tax: null),
            Item("no-name", name: " "),
            Item("negative", price: -1m),
            Item("oversized", price: 1000000m),
            Item("unknown-type", type: 15),
            Item("good"),
        };
        var result = XdArticleCatalogMapper.Map(Guid.NewGuid(), Families, rows);
        Assert.Equal("good", Assert.Single(result.Articles).Key);
        Assert.Equal(5, result.Skipped);
        Assert.Contains("no-tax", result.SeenArticleKeys);
        Assert.Contains("no-name", result.SeenArticleKeys);
        Assert.DoesNotContain("unknown-type", result.SeenArticleKeys);
    }

    [Fact]
    public void Discontinued_articles_are_kept_in_the_snapshot_for_reconciliation()
    {
        var result = XdArticleCatalogMapper.Map(
            Guid.NewGuid(),
            Families,
            [Item() with { Discontinued = true }]
        );
        Assert.True(Assert.Single(result.Articles).Discontinued);
    }

    [Fact]
    public void Invalid_commercial_data_does_not_hide_an_explicit_discontinuation()
    {
        var result = XdArticleCatalogMapper.Map(
            Guid.NewGuid(),
            Families,
            [Item(tax: null) with { Discontinued = true }]
        );
        Assert.Empty(result.Articles);
        Assert.Contains("A", result.SeenArticleKeys);
        Assert.Contains("A", result.DiscontinuedArticleKeys!);
        Assert.Equal(1, result.Skipped);
    }

    [Fact]
    public void Cycles_missing_parents_and_excessive_depth_are_not_imported()
    {
        XdFamilyRow[] families =
        [
            new(1, "Ciclo", 2, 0, true),
            new(2, "Ciclo", 1, 0, true),
            new(3, "Órfã", 99, 0, true),
            new(4, "Raiz", 0, 0, true),
            new(5, "2", 4, 0, true),
            new(6, "3", 5, 0, true),
            new(7, "4", 6, 0, true),
            new(8, "5", 7, 0, true),
            new(9, "6", 8, 0, true),
        ];
        var result = XdArticleCatalogMapper.Map(
            Guid.NewGuid(),
            families,
            [Item(family: 1), Item("B", 3), Item("C", 9)]
        );
        Assert.Equal(5, result.Families.Count);
        Assert.Empty(result.Articles);
        Assert.Equal(7, result.Skipped);
    }

    [Fact]
    public void Duplicate_external_keys_fail_closed_instead_of_choosing_a_row()
    {
        Assert.Throws<XdUnavailableException>(() =>
            XdArticleCatalogMapper.Map(Guid.NewGuid(), Families, [Item("A"), Item("a")])
        );
    }
}
