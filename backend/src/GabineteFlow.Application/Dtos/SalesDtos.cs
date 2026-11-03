using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Dtos;

public sealed record BrandingView(string? Name);

public sealed record ArticleFamilyView(
    Guid Id,
    int Version,
    string Name,
    Guid? ParentId,
    int SortOrder,
    bool Active,
    bool FromXd
);

public sealed record CreateArticleFamily(string Name, Guid? ParentId = null, int SortOrder = 0);

public sealed record UpdateArticleFamily(string Name, Guid? ParentId, int SortOrder, int Version);

public sealed record ArticleView(
    Guid Id,
    int Version,
    string? Code,
    string Name,
    ArticleKind Kind,
    decimal Price,
    decimal TaxRate,
    Guid? FamilyId,
    bool Active,
    bool Sellable,
    bool FromXd
);

public sealed record CreateArticle(
    string Name,
    decimal Price,
    decimal TaxRate,
    ArticleKind Kind,
    Guid? FamilyId = null,
    string? Code = null
);

public sealed record UpdateArticle(
    string Name,
    decimal Price,
    decimal TaxRate,
    ArticleKind Kind,
    Guid? FamilyId,
    string? Code,
    int Version
);

public sealed record SetArticleActive(bool Active, int Version);

public sealed record SaleItem(Guid ArticleId, int Quantity);

public sealed record CreateSale(PaymentMethod Method, IReadOnlyList<SaleItem> Items, Guid? PatientId = null);

public sealed record VoidSale(string Reason);

public sealed record SaleLineView(
    Guid ArticleId,
    string? Code,
    string Name,
    int Quantity,
    decimal UnitPrice,
    decimal TaxRate,
    decimal LineTotal
);

public sealed record SaleView(
    Guid Id,
    string Reference,
    Guid? PatientId,
    string? PatientName,
    PaymentMethod Method,
    decimal Total,
    DateTimeOffset CreatedAt,
    DateTimeOffset? VoidedAt,
    string? VoidReason,
    IReadOnlyList<SaleLineView> Lines
);

public sealed record CreatedSale(SaleView Sale, bool Replayed);
