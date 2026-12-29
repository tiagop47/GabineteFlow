using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Abstractions;

/// <summary>Articles, families and till sales of one clinic. Every call is scoped by clinic.</summary>
public interface ISalesRepository
{
    Task<IReadOnlyList<ArticleFamilyView>> ListFamiliesAsync(Guid clinic, CancellationToken ct);
    Task<IReadOnlyList<ArticleView>> ListArticlesAsync(Guid clinic, CancellationToken ct);

    Task<ArticleFamilyView> AddFamilyAsync(
        ClinicContext context,
        CreateArticleFamily request,
        CancellationToken ct
    );

    Task<ArticleFamilyView> UpdateFamilyAsync(
        ClinicContext context,
        Guid id,
        UpdateArticleFamily request,
        CancellationToken ct
    );

    Task DeactivateFamilyAsync(ClinicContext context, Guid id, CancellationToken ct);
    Task<ArticleView> AddArticleAsync(ClinicContext context, CreateArticle request, CancellationToken ct);

    Task<ArticleView> UpdateArticleAsync(
        ClinicContext context,
        Guid id,
        UpdateArticle request,
        CancellationToken ct
    );

    Task<ArticleView> SetArticleActiveAsync(
        ClinicContext context,
        Guid id,
        SetArticleActive request,
        CancellationToken ct
    );

    Task<SaleView?> FindSaleByKeyAsync(Guid clinic, string idempotencyKey, CancellationToken ct);

    Task<IReadOnlyList<(Article Article, int Quantity)>> LoadSaleItemsAsync(
        Guid clinic,
        IReadOnlyList<SaleItem> items,
        CancellationToken ct
    );

    Task EnsurePatientAsync(Guid clinic, Guid patient, CancellationToken ct);

    /// <returns>False when another request with the same key won the race.</returns>
    Task<bool> AddSaleAsync(
        ClinicContext context,
        Sale sale,
        CashMovement movement,
        DateOnly day,
        CancellationToken ct
    );

    Task<SaleView?> GetSaleAsync(Guid clinic, Guid id, CancellationToken ct);

    Task<IReadOnlyList<SaleView>> ListSalesAsync(
        Guid clinic,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct
    );

    Task<IReadOnlyList<SaleView>> ListPatientSalesAsync(Guid clinic, Guid patient, CancellationToken ct);

    /// <summary>Every sale of one patient in the given clinics, without a row cap (GDPR export).</summary>
    Task<IReadOnlyList<SaleView>> ExportPatientSalesAsync(
        IReadOnlyCollection<Guid> clinicIds,
        Guid patient,
        CancellationToken ct
    );

    Task VoidSaleAsync(
        ClinicContext context,
        Guid id,
        string reason,
        DateTimeOffset at,
        DateOnly day,
        CancellationToken ct
    );
}
