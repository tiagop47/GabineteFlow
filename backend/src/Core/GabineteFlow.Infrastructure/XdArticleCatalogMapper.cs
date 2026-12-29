using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Infrastructure;

internal sealed record XdFamilyRow(int Id, string? Name, int ParentId, int SortOrder, bool Active);

internal sealed record XdArticleRow(
    string? Key,
    string? Name,
    decimal? Price,
    decimal? TaxRate,
    int ItemType,
    int? FamilyId,
    bool Discontinued
);

internal static class XdArticleCatalogMapper
{
    internal static XdArticleCatalog Map(
        Guid connectionId,
        IReadOnlyList<XdFamilyRow> families,
        IReadOnlyList<XdArticleRow> articles
    )
    {
        var (mappedFamilies, roots) = MapFamilies(families);
        var skipped = families.Count - mappedFamilies.Count;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var discontinued = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mappedArticles = new List<XdCatalogArticle>();
        foreach (var item in articles)
        {
            var key = item.Key?.Trim();
            if (!string.IsNullOrEmpty(key) && !allKeys.Add(key))
            {
                throw new XdUnavailableException();
            }

            if (item.ItemType == 0 && !string.IsNullOrEmpty(key))
            {
                seen.Add(key);
            }

            if (item.Discontinued && !string.IsNullOrEmpty(key))
            {
                discontinued.Add(key);
            }

            var familyId = item.FamilyId is > 0 ? item.FamilyId : null;
            var article = MapImportableArticle(item, key, familyId, roots);
            if (article is null)
            {
                skipped++;
                continue;
            }

            mappedArticles.Add(article);
        }

        return new XdArticleCatalog(
            connectionId,
            mappedFamilies,
            mappedArticles,
            seen,
            skipped,
            discontinued
        );
    }

    /// <summary>Keeps families whose parent chain is valid, with the root of each one.</summary>
    private static (List<XdCatalogFamily> Families, Dictionary<int, XdFamilyRow> Roots) MapFamilies(
        IReadOnlyList<XdFamilyRow> families
    )
    {
        var byId = families.ToDictionary(x => x.Id);
        var mappedFamilies = new List<XdCatalogFamily>();
        var roots = new Dictionary<int, XdFamilyRow>();
        foreach (var family in families)
        {
            var root = FindValidRoot(family, byId);
            if (root is null)
            {
                continue;
            }

            roots.Add(family.Id, root);
            mappedFamilies.Add(
                new XdCatalogFamily(
                    family.Id,
                    family.Name!.Trim(),
                    family.Active,
                    family.ParentId == 0 ? null : family.ParentId,
                    family.SortOrder
                )
            );
        }

        return (mappedFamilies, roots);
    }

    // Null when the chain has a cycle, is too deep, misses a parent or contains an invalid family.
    private static XdFamilyRow? FindValidRoot(XdFamilyRow family, Dictionary<int, XdFamilyRow> byId)
    {
        var current = family;
        var path = new HashSet<int>();
        while (true)
        {
            if (
                !path.Add(current.Id)
                || path.Count > ArticleFamily.MaxDepth
                || current.Id <= 0
                || string.IsNullOrWhiteSpace(current.Name)
                || current.Name.Trim().Length > ArticleFamily.MaxNameLength
            )
            {
                return null;
            }

            if (current.ParentId == 0)
            {
                return current;
            }

            if (!byId.TryGetValue(current.ParentId, out var parent))
            {
                return null;
            }

            current = parent;
        }
    }

    // Null when XD data cannot become a valid article: the row is skipped, never imported half-way.
    private static XdCatalogArticle? MapImportableArticle(
        XdArticleRow item,
        string? key,
        int? familyId,
        Dictionary<int, XdFamilyRow> roots
    )
    {
        if (
            string.IsNullOrWhiteSpace(key)
            || !HasImportableValues(item, key)
            || (familyId.HasValue && !roots.ContainsKey(familyId.Value))
        )
        {
            return null;
        }

        // Name, price and tax rate were verified by HasImportableValues.
        var kind = IsServiceFamily(familyId, roots) ? ArticleKind.Service : ArticleKind.Product;
        return new XdCatalogArticle(
            key,
            item.Name!.Trim(),
            decimal.Round(item.Price!.Value, 2, MidpointRounding.AwayFromZero),
            item.TaxRate!.Value,
            kind,
            familyId,
            item.Discontinued
        );
    }

    private static bool HasImportableValues(XdArticleRow item, string key)
    {
        return key.Length <= Article.MaxCodeLength
            && item.ItemType == 0
            && !string.IsNullOrWhiteSpace(item.Name)
            && item.Name.Trim().Length <= Article.MaxNameLength
            && item.Price is >= 0 and <= 999999.99m
            && item.TaxRate is >= 0 and <= 100
            && decimal.Round(item.TaxRate.Value, 2) == item.TaxRate;
    }

    private static bool IsServiceFamily(int? familyId, Dictionary<int, XdFamilyRow> roots)
    {
        return familyId.HasValue
            && string.Equals(
                roots[familyId.Value].Name?.Trim(),
                "Serviços",
                StringComparison.OrdinalIgnoreCase
            );
    }
}
