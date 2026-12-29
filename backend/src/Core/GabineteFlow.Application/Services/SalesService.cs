using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Application.Services;

/// <summary>
///     Articles and the till. Works the same with or without the XD: a sale is local and never writes to the
///     XD, and it is not a tax document.
/// </summary>
public sealed class SalesService(
    ISalesRepository store,
    IWorkspaceCatalogRepository clinics,
    TimeProvider clock
)
{
    public Task<IReadOnlyList<ArticleFamilyView>> ListFamiliesAsync(Guid clinic, CancellationToken ct)
    {
        return store.ListFamiliesAsync(clinic, ct);
    }

    public Task<IReadOnlyList<ArticleView>> ListArticlesAsync(Guid clinic, CancellationToken ct)
    {
        return store.ListArticlesAsync(clinic, ct);
    }

    public Task<ArticleFamilyView> AddFamilyAsync(
        ClinicContext context,
        CreateArticleFamily request,
        CancellationToken ct
    )
    {
        return store.AddFamilyAsync(context, request, ct);
    }

    public Task<ArticleFamilyView> UpdateFamilyAsync(
        ClinicContext context,
        Guid id,
        UpdateArticleFamily request,
        CancellationToken ct
    )
    {
        return store.UpdateFamilyAsync(context, id, request, ct);
    }

    public Task DeactivateFamilyAsync(ClinicContext context, Guid id, CancellationToken ct)
    {
        return store.DeactivateFamilyAsync(context, id, ct);
    }

    public Task<ArticleView> AddArticleAsync(
        ClinicContext context,
        CreateArticle request,
        CancellationToken ct
    )
    {
        return store.AddArticleAsync(context, request, ct);
    }

    public Task<ArticleView> UpdateArticleAsync(
        ClinicContext context,
        Guid id,
        UpdateArticle request,
        CancellationToken ct
    )
    {
        return store.UpdateArticleAsync(context, id, request, ct);
    }

    public Task<ArticleView> SetArticleActiveAsync(
        ClinicContext context,
        Guid id,
        SetArticleActive request,
        CancellationToken ct
    )
    {
        return store.SetArticleActiveAsync(context, id, request, ct);
    }

    public async Task<CreatedSale> SellAsync(
        ClinicContext context,
        CreateSale request,
        string? idempotencyKey,
        CancellationToken ct
    )
    {
        var key = Rules.Text(idempotencyKey, Sale.MaxIdempotencyKeyLength, "Idempotency-Key");
        var earlier = await store.FindSaleByKeyAsync(context.ClinicId, key, ct);
        if (earlier is not null)
        {
            return new CreatedSale(Replay(earlier, request), true);
        }

        var zone = await ClinicZoneAsync(context.ClinicId, ct);
        if (request.PatientId is Guid patient)
        {
            await store.EnsurePatientAsync(context.ClinicId, patient, ct);
        }

        var items = await store.LoadSaleItemsAsync(context.ClinicId, request.Items, ct);
        var now = clock.GetUtcNow();
        var day = CashRegisterCalculator.LocalDate(now, zone);
        var sale = Sale.Create(
            context.ClinicId,
            items,
            request.Method,
            request.PatientId,
            context.ActorId,
            now,
            key
        );
        var movement = CashMovement.Create(
            context.ClinicId,
            CashMovementType.Income,
            sale.Method,
            sale.Total,
            $"Venda {sale.Reference}",
            context.ActorId,
            now,
            patientId: sale.PatientId,
            saleId: sale.Id
        );

        if (await store.AddSaleAsync(context, sale, movement, day, ct))
        {
            return new CreatedSale(await GetSaleAsync(context.ClinicId, sale.Id, ct), false);
        }

        var winner =
            await store.FindSaleByKeyAsync(context.ClinicId, key, ct)
            ?? throw new ConflictException("Não foi possível confirmar a venda. Atualize antes de repetir.");
        return new CreatedSale(Replay(winner, request), true);
    }

    public async Task<SaleView> GetSaleAsync(Guid clinic, Guid id, CancellationToken ct)
    {
        return await store.GetSaleAsync(clinic, id, ct) ?? throw new NotFoundException();
    }

    public async Task<SaleView> GetSaleByKeyAsync(Guid clinic, string key, CancellationToken ct)
    {
        var validated = Rules.Text(key, Sale.MaxIdempotencyKeyLength, "Idempotency-Key");
        return await store.FindSaleByKeyAsync(clinic, validated, ct) ?? throw new NotFoundException();
    }

    public async Task<IReadOnlyList<SaleView>> ListSalesAsync(
        Guid clinic,
        DateOnly date,
        CancellationToken ct
    )
    {
        // timestamptz parameters must be UTC; the local offset is rejected by Npgsql in summer time.
        var (fromUtc, toUtc) = CashRegisterCalculator.DayWindowUtc(date, await ClinicZoneAsync(clinic, ct));
        return await store.ListSalesAsync(clinic, fromUtc, toUtc, ct);
    }

    public async Task<IReadOnlyList<SaleView>> ListPatientSalesAsync(
        Guid clinic,
        Guid patient,
        CancellationToken ct
    )
    {
        await store.EnsurePatientAsync(clinic, patient, ct);
        return await store.ListPatientSalesAsync(clinic, patient, ct);
    }

    public async Task<SaleView> VoidAsync(
        ClinicContext context,
        Guid id,
        VoidSale request,
        CancellationToken ct
    )
    {
        var zone = await ClinicZoneAsync(context.ClinicId, ct);
        var now = clock.GetUtcNow();
        var day = CashRegisterCalculator.LocalDate(now, zone);
        await store.VoidSaleAsync(context, id, request.Reason, now, day, ct);
        return await GetSaleAsync(context.ClinicId, id, ct);
    }

    // A retry returns the first sale; the same key with another basket is a client bug, not a retry.
    private static SaleView Replay(SaleView sale, CreateSale request)
    {
        var requested = request
            .Items.GroupBy(x => x.ArticleId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));
        var same =
            sale.Method == request.Method
            && sale.PatientId == request.PatientId
            && sale.Lines.Count == requested.Count
            && sale.Lines.All(x => requested.GetValueOrDefault(x.ArticleId) == x.Quantity);
        return same
            ? sale
            : throw new ConflictException("Esta chave já foi usada noutra venda. Atualize antes de repetir.");
    }

    private async Task<TimeZoneInfo> ClinicZoneAsync(Guid clinic, CancellationToken ct)
    {
        var workspace = await clinics.GetWorkspaceAsync(clinic, ct);
        return TimeZoneInfo.FindSystemTimeZoneById(workspace.TimeZone);
    }
}
