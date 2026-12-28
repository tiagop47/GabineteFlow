using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Dtos;

public sealed record XdCatalogFamily(int Id, string Name, bool Active, int? ParentId, int SortOrder);

/// <summary>Read-only XD commercial data. Price includes VAT; TaxRate is a percentage.</summary>
public sealed record XdCatalogArticle(
    string Key,
    string Name,
    decimal Price,
    decimal TaxRate,
    ArticleKind Kind,
    int? FamilyId,
    bool Discontinued
);

public sealed record XdArticleCatalog(
    Guid ConnectionId,
    IReadOnlyList<XdCatalogFamily> Families,
    IReadOnlyList<XdCatalogArticle> Articles,
    IReadOnlySet<string> SeenArticleKeys,
    int Skipped,
    IReadOnlySet<string>? DiscontinuedArticleKeys = null
);

public sealed record XdArticleImportResult(
    int ImportedArticles,
    int UpdatedArticles,
    int ImportedFamilies,
    int UpdatedFamilies,
    int Skipped
);
