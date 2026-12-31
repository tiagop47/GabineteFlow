using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Invoicing;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class SalesRepository(
    ApplicationDbContext db,
    TimeProvider clock,
    IFiscalPlanner? fiscalPlanner = null,
    ICallerContextAccessor? caller = null
) : ISalesRepository
{
    private readonly ClinicOrganizationScope scope = new(db, caller);
    private Guid? SessionOrganization => scope.SessionOrganization;
    private const int MaxCatalogRows = 5000;
    private const int MaxListedSales = 1000;
    private const string StaleRecord = "O registo foi alterado. Atualize antes de guardar.";

    public async Task<IReadOnlyList<ArticleFamilyView>> ListFamiliesAsync(
        Guid clinic,
        CancellationToken ct
    ) =>
        await db
            .ArticleFamilies.AsNoTracking()
            .Where(x => x.ClinicId == clinic)
            .OrderBy(x => x.SortOrder)
            .ThenBy(x => x.Name)
            .Take(MaxCatalogRows)
            .Select(x => new ArticleFamilyView(
                x.Id,
                x.Version,
                x.Name,
                x.ParentId,
                x.SortOrder,
                x.Active,
                x.XdGroupId != null
            ))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<ArticleView>> ListArticlesAsync(Guid clinic, CancellationToken ct) =>
        await db
            .Articles.AsNoTracking()
            .Where(x => x.ClinicId == clinic)
            .OrderByDescending(x => x.Active && !x.DiscontinuedInXd && x.Price > 0)
            .ThenBy(x => x.Name)
            .Take(MaxCatalogRows)
            .Select(x => new ArticleView(
                x.Id,
                x.Version,
                x.Code,
                x.Name,
                x.Kind,
                x.Price,
                x.TaxRate,
                x.FamilyId,
                x.Active,
                x.Active && !x.DiscontinuedInXd && x.Price > 0,
                x.XdItemKey != null
            ))
            .ToListAsync(ct);

    public async Task<ArticleFamilyView> AddFamilyAsync(
        ClinicContext context,
        CreateArticleFamily request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await ArticleCatalogLock.AcquireAsync(db, context.ClinicId, ct);
        var family = new ArticleFamily(context.ClinicId, request.Name, request.SortOrder);
        family.MoveTo(request.ParentId, await FamilyParentsAsync(context.ClinicId, ct));
        db.ArticleFamilies.Add(family);
        Audit(context, "ArticleFamily.Created", family.Id);
        await Save(ct);
        await transaction.CommitAsync(ct);

        return View(family);
    }

    public async Task<ArticleFamilyView> UpdateFamilyAsync(
        ClinicContext context,
        Guid id,
        UpdateArticleFamily request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await ArticleCatalogLock.AcquireAsync(db, context.ClinicId, ct);
        var family = await FamilyAsync(context.ClinicId, id, ct);
        if (family.Version != request.Version)
            throw new StaleVersionException();
        family.Update(request.Name, request.SortOrder);
        family.MoveTo(request.ParentId, await FamilyParentsAsync(context.ClinicId, ct));
        Audit(context, "ArticleFamily.Updated", id);
        await Save(ct);
        await transaction.CommitAsync(ct);
        return View(family);
    }

    public async Task DeactivateFamilyAsync(ClinicContext context, Guid id, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await ArticleCatalogLock.AcquireAsync(db, context.ClinicId, ct);
        var family = await FamilyAsync(context.ClinicId, id, ct);
        var inUse =
            await db.ArticleFamilies.AnyAsync(
                x => x.ClinicId == context.ClinicId && x.ParentId == id && x.Active,
                ct
            )
            || await db.Articles.AnyAsync(
                x => x.ClinicId == context.ClinicId && x.FamilyId == id && x.Active,
                ct
            );
        if (inUse)
            throw new ConflictException("Esta família ainda tem artigos ou subfamílias ativos.");
        family.Deactivate();
        Audit(context, "ArticleFamily.Deactivated", id);
        await Save(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task<ArticleView> AddArticleAsync(
        ClinicContext context,
        CreateArticle request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await ArticleCatalogLock.AcquireAsync(db, context.ClinicId, ct);
        await EnsureFamilyAsync(context.ClinicId, request.FamilyId, ct);
        var article = new Article(
            context.ClinicId,
            request.Name,
            request.Price,
            request.TaxRate,
            request.Kind,
            request.FamilyId,
            request.Code
        );
        db.Articles.Add(article);
        Audit(context, "Article.Created", article.Id);
        await Save(ct);
        await transaction.CommitAsync(ct);
        return View(article);
    }

    public async Task<ArticleView> UpdateArticleAsync(
        ClinicContext context,
        Guid id,
        UpdateArticle request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await ArticleCatalogLock.AcquireAsync(db, context.ClinicId, ct);
        var article = await ArticleAsync(context.ClinicId, id, request.Version, ct);
        await EnsureFamilyAsync(context.ClinicId, request.FamilyId, ct);
        article.Update(
            request.Name,
            request.Price,
            request.TaxRate,
            request.Kind,
            request.FamilyId,
            request.Code
        );
        Audit(context, "Article.Updated", id);
        await Save(ct);
        await transaction.CommitAsync(ct);
        return View(article);
    }

    public async Task<ArticleView> SetArticleActiveAsync(
        ClinicContext context,
        Guid id,
        SetArticleActive request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await ArticleCatalogLock.AcquireAsync(db, context.ClinicId, ct);
        var article = await ArticleAsync(context.ClinicId, id, request.Version, ct);
        if (
            request.Active
            && article.FamilyId is Guid familyId
            && !await db.ArticleFamilies.AnyAsync(
                x => x.ClinicId == context.ClinicId && x.Id == familyId && x.Active,
                ct
            )
        )
            throw new ConflictException(
                "A família deste artigo está desativada. Reative a família ou altere a família do artigo antes de o ativar."
            );
        article.SetActive(request.Active);
        Audit(context, request.Active ? "Article.Activated" : "Article.Deactivated", id);
        await Save(ct);
        await transaction.CommitAsync(ct);
        return View(article);
    }

    public async Task<SaleView?> FindSaleByKeyAsync(Guid clinic, string idempotencyKey, CancellationToken ct)
    {
        var id = await db
            .Sales.AsNoTracking()
            .Where(x =>
                x.ClinicId == clinic
                && x.IdempotencyKey == idempotencyKey
                && (
                    SessionOrganization == null
                    || EF.Property<Guid>(x, "OrganizationId") == SessionOrganization
                )
            )
            .Select(x => (Guid?)x.Id)
            .SingleOrDefaultAsync(ct);
        return id is null ? null : await GetSaleAsync(clinic, id.Value, ct);
    }

    public async Task<IReadOnlyList<(Article Article, int Quantity)>> LoadSaleItemsAsync(
        Guid clinic,
        IReadOnlyList<SaleItem> items,
        CancellationToken ct
    )
    {
        var ids = items.Select(x => x.ArticleId).Distinct().ToList();
        var articles = await db
            .Articles.AsNoTracking()
            .Where(x => x.ClinicId == clinic && ids.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        if (articles.Count != ids.Count)
            throw new NotFoundException();
        return items.Select(x => (articles[x.ArticleId], x.Quantity)).ToList();
    }

    public async Task EnsurePatientAsync(Guid clinic, Guid patient, CancellationToken ct)
    {
        var organization = await OrganizationAsync(clinic, ct);
        var state =
            await db
                .Patients.AsNoTracking()
                .Where(x => x.OrganizationId == organization && x.Id == patient)
                .Select(x => new
                {
                    x.Active,
                    x.IsArchived,
                    x.IsAnonymized,
                })
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        if (state.IsAnonymized)
            throw new ConflictException("Não é possível registar vendas para um cliente anonimizado.");
        if (!state.Active || state.IsArchived)
            throw new ConflictException("Não é possível registar vendas para um cliente arquivado.");
    }

    public async Task<bool> AddSaleAsync(
        ClinicContext context,
        Sale sale,
        CashMovement movement,
        DateOnly day,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var movementDay = await ClinicDayAsync(context.ClinicId, movement.CreatedAt, day, ct);
        await CashDayLock.AcquireAsync(db, context.ClinicId, movementDay, ct);
        if (
            await db.Sales.AnyAsync(
                x => x.ClinicId == context.ClinicId && x.IdempotencyKey == sale.IdempotencyKey,
                ct
            )
        )
            return false; // The service reloads the winner and validates the original intent.
        await EnsureDayOpenAsync(context.ClinicId, movementDay, ct);
        var organization = await OrganizationAsync(context.ClinicId, ct);
        if (sale.PatientId is { } salePatientId)
        {
            await AvailabilityRepository.LockPatientAsync(db, context.ClinicId, salePatientId, ct);
            var patientState =
                await db
                    .Patients.AsNoTracking()
                    .Where(x => x.OrganizationId == organization && x.Id == salePatientId)
                    .Select(x => new
                    {
                        x.Active,
                        x.IsArchived,
                        x.IsAnonymized,
                    })
                    .SingleOrDefaultAsync(ct)
                ?? throw new NotFoundException();
            if (patientState.IsAnonymized)
                throw new ConflictException("Não é possível registar vendas para um cliente anonimizado.");
            if (!patientState.Active || patientState.IsArchived)
                throw new ConflictException("Não é possível registar vendas para um cliente arquivado.");
        }
        movement.AssignCashDate(movementDay);
        // The sale, its money, its packs and its audit entry commit together or not at all.
        db.Sales.Add(sale);
        db.CashMovements.Add(movement);
        var pack = await AddSessionPacksAsync(context, sale, ct);
        if (pack)
            movement.AssignFiscalChannel(FiscalChannel.Externo);
        if (fiscalPlanner is not null)
        {
            var timeZone = await db
                .Clinics.Where(x => x.Id == context.ClinicId)
                .Select(x => x.TimeZone)
                .SingleAsync(ct);
            await fiscalPlanner.PlanSaleAsync(organization, sale, movement, pack, movementDay, timeZone, ct);
        }
        Audit(context, "Sale.Created", sale.Id);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            if (movement.FiscalChannel == FiscalChannel.Moloni)
                fiscalPlanner?.SignalCommitted();
            return true;
        }
        catch (DbUpdateException ex)
            when (ex.InnerException
                    is PostgresException { ConstraintName: "IX_Sales_ClinicId_IdempotencyKey" }
            )
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    public async Task<SaleView?> GetSaleAsync(Guid clinic, Guid id, CancellationToken ct) =>
        (await QuerySalesAsync(clinic, db.Sales.Where(x => x.Id == id), 1, ct)).SingleOrDefault();

    public Task<IReadOnlyList<SaleView>> ListSalesAsync(
        Guid clinic,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct
    ) =>
        QuerySalesAsync(
            clinic,
            db.Sales.Where(x => x.CreatedAt >= from && x.CreatedAt < to),
            MaxListedSales,
            ct
        );

    public Task<IReadOnlyList<SaleView>> ListPatientSalesAsync(
        Guid clinic,
        Guid patient,
        CancellationToken ct
    ) => QuerySalesAsync(clinic, db.Sales.Where(x => x.PatientId == patient), MaxListedSales, ct);

    public Task<IReadOnlyList<SaleView>> ExportPatientSalesAsync(
        IReadOnlyCollection<Guid> clinicIds,
        Guid patient,
        CancellationToken ct
    ) =>
        ProjectSalesAsync(
            db.Sales.Where(x => clinicIds.Contains(x.ClinicId) && x.PatientId == patient)
                .OrderByDescending(x => x.CreatedAt)
                .ThenBy(x => x.Id),
            ct
        );

    public async Task VoidSaleAsync(
        ClinicContext context,
        Guid id,
        string reason,
        DateTimeOffset at,
        DateOnly day,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var movementDay = await ClinicDayAsync(context.ClinicId, at, day, ct);
        await CashDayLock.AcquireAsync(db, context.ClinicId, movementDay, ct);
        await EnsureDayOpenAsync(context.ClinicId, movementDay, ct);
        var organization = await OrganizationAsync(context.ClinicId, ct);
        var sale =
            await db.Sales.SingleOrDefaultAsync(
                x =>
                    x.ClinicId == context.ClinicId
                    && x.Id == id
                    && (
                        SessionOrganization == null
                        || EF.Property<Guid>(x, "OrganizationId") == SessionOrganization
                    ),
                ct
            ) ?? throw new NotFoundException();
        if (sale.PatientId is { } patientId)
        {
            await AvailabilityRepository.LockPatientAsync(db, context.ClinicId, patientId, ct);
            if (
                await db.Patients.AnyAsync(
                    x => x.OrganizationId == organization && x.Id == patientId && x.IsAnonymized,
                    ct
                )
            )
                reason = PrivacySafeVoidReason(reason);
        }
        var packs = await db
            .PatientSessionPacks.Where(x => x.ClinicId == context.ClinicId && x.SaleId == id)
            .ToListAsync(ct);
        if (packs.Any(x => x.ConsumedSessions > 0))
            throw new ConflictException(
                "Não é possível anular a venda porque já foram consumidas sessões deste pack."
            );
        sale.Void(context.ActorId, reason, at);
        foreach (var pack in packs.Where(x => x.VoidedAtUtc == null))
        {
            var previousRemaining = pack.RemainingSessions;
            pack.Void(at);
            if (previousRemaining > 0)
                db.SessionPackLedgerEntries.Add(
                    SessionPackLedgerEntry.VoidPack(
                        context.ClinicId,
                        pack.Id,
                        pack.PatientId,
                        previousRemaining,
                        context.ActorId,
                        at
                    )
                );
        }
        // The reversal mirrors the channel of the sale's income movement so XD-billed sales net
        // to zero on the same fiscal channel instead of leaking an unmatched expense.
        var originalChannel = await db
            .CashMovements.AsNoTracking()
            .Where(x =>
                x.ClinicId == context.ClinicId && x.SaleId == sale.Id && x.Type == CashMovementType.Income
            )
            .Select(x => (FiscalChannel?)x.FiscalChannel)
            .FirstOrDefaultAsync(ct);
        var reversal = CashMovement.Create(
            context.ClinicId,
            CashMovementType.Expense,
            sale.Method,
            sale.Total,
            $"Anulação da venda {sale.Reference}",
            context.ActorId,
            at,
            patientId: sale.PatientId,
            saleId: sale.Id,
            cashDate: movementDay
        );
        if (originalChannel is not null)
            reversal.AssignFiscalChannel(originalChannel.Value);
        db.CashMovements.Add(reversal);
        if (fiscalPlanner is not null)
        {
            await fiscalPlanner.RequestSaleVoidAsync(
                organization,
                context.ClinicId,
                id,
                at,
                context.ActorId,
                ct
            );
        }
        Audit(context, "Sale.Voided", id);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            fiscalPlanner?.SignalCommitted();
        }
        catch (DbUpdateConcurrencyException)
        {
            // VoidedAt is the concurrency token: two voids cannot both give the money back.
            throw new ConflictException("Esta venda já foi anulada.");
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // A concurrent void already planned the credit note for this sale.
            throw new ConflictException("Esta venda já foi anulada.");
        }
    }

    // A line whose article has an active pack template grants sessions to the sale's patient,
    // in the same transaction as the sale itself.
    private async Task<bool> AddSessionPacksAsync(ClinicContext context, Sale sale, CancellationToken ct)
    {
        var articleIds = sale.Lines.Select(x => x.ArticleId).Distinct().ToList();
        var templates = await db
            .SessionPackTemplates.AsNoTracking()
            .Where(x => x.ClinicId == context.ClinicId && x.Active && articleIds.Contains(x.ArticleId))
            .ToDictionaryAsync(x => x.ArticleId, ct);
        if (templates.Count == 0)
            return false;
        if (sale.PatientId is not { } patientId)
            throw new DomainException(
                "A venda inclui um pack de sessões e tem de estar associada a um cliente."
            );
        // Same patient lock as anonymization and pack adjustments, held until commit, so a pack is never
        // granted to a patient whose anonymization already checked the balances. Lock order: the cash-day
        // lock (EnsureDayOpenAsync) before the patient lock; no path takes them in the opposite order.
        await AvailabilityRepository.LockPatientAsync(db, context.ClinicId, patientId, ct);
        var organization = await OrganizationAsync(context.ClinicId, ct);
        var patient =
            await db.Patients.SingleOrDefaultAsync(
                x => x.OrganizationId == organization && x.Id == patientId,
                ct
            ) ?? throw new NotFoundException();
        if (!patient.Active || patient.IsArchived || patient.IsAnonymized)
            throw new ConflictException("O cliente tem de estar ativo para comprar um pack de sessões.");
        foreach (var line in sale.Lines.Where(x => templates.ContainsKey(x.ArticleId)))
        {
            var template = templates[line.ArticleId];
            var granted = template.SessionCount * line.Quantity;
            var pack = new PatientSessionPack(
                context.ClinicId,
                patientId,
                template.Id,
                sale.Id,
                line.Id,
                line.Name,
                template.ServiceId,
                granted,
                sale.CreatedAt,
                template.ValidityDays is { } days ? sale.CreatedAt.AddDays(days) : null
            );
            db.PatientSessionPacks.Add(pack);
            db.SessionPackLedgerEntries.Add(
                SessionPackLedgerEntry.Purchase(
                    context.ClinicId,
                    pack.Id,
                    patientId,
                    granted,
                    context.ActorId,
                    sale.CreatedAt
                )
            );
        }
        return true;
    }

    private Task<IReadOnlyList<SaleView>> QuerySalesAsync(
        Guid clinic,
        IQueryable<Sale> sales,
        int limit,
        CancellationToken ct
    ) =>
        ProjectSalesAsync(
            sales
                .Where(x =>
                    x.ClinicId == clinic
                    && (
                        SessionOrganization == null
                        || EF.Property<Guid>(x, "OrganizationId") == SessionOrganization
                    )
                )
                .OrderByDescending(x => x.CreatedAt)
                .Take(limit),
            ct
        );

    private static async Task<IReadOnlyList<SaleView>> ProjectSalesAsync(
        IQueryable<Sale> sales,
        CancellationToken ct
    )
    {
        var rows = await sales
            .AsNoTracking()
            .Select(x => new
            {
                x.Id,
                x.PatientId,
                PatientName = x.Patient != null ? x.Patient.Name : null,
                x.Method,
                x.Total,
                x.CreatedAt,
                x.VoidedAt,
                x.VoidReason,
                Lines = x
                    .Lines.OrderBy(l => l.Name)
                    .Select(l => new SaleLineView(
                        l.ArticleId,
                        l.Code,
                        l.Name,
                        l.Quantity,
                        l.UnitPrice,
                        l.TaxRate,
                        l.LineTotal
                    ))
                    .ToList(),
            })
            .AsSplitQuery()
            .ToListAsync(ct);
        return rows.Select(x => new SaleView(
                x.Id,
                Sale.ReferenceOf(x.Id),
                x.PatientId,
                x.PatientName,
                x.Method,
                x.Total,
                x.CreatedAt,
                x.VoidedAt,
                x.VoidReason,
                x.Lines
            ))
            .ToList();
    }

    private async Task<DateOnly> ClinicDayAsync(
        Guid clinic,
        DateTimeOffset instant,
        DateOnly fallback,
        CancellationToken ct
    )
    {
        var timeZoneId = await db
            .Clinics.AsNoTracking()
            .Where(x => x.Id == clinic)
            .Select(x => x.TimeZone)
            .SingleOrDefaultAsync(ct);
        return timeZoneId is null
            ? fallback
            : CashRegisterCalculator.LocalDate(instant, TimeZoneInfo.FindSystemTimeZoneById(timeZoneId));
    }

    private static string PrivacySafeVoidReason(string reason)
    {
        Rules.Text(reason, Sale.MaxVoidReasonLength, "Motivo");
        return "Motivo anonimizado";
    }

    // The caller holds the cash-day lock shared with the close.
    private async Task EnsureDayOpenAsync(Guid clinic, DateOnly day, CancellationToken ct)
    {
        if (
            await db.CashClosures.AnyAsync(
                x => x.ClinicId == clinic && x.Date == day && x.ReopenedAt == null,
                ct
            )
        )
            throw new ConflictException(
                "O fecho de caixa de hoje já foi feito. Peça a um administrador para o reabrir antes de continuar.",
                "SalesCashDayClosed"
            );
    }

    private async Task<Dictionary<Guid, Guid?>> FamilyParentsAsync(Guid clinic, CancellationToken ct) =>
        await db
            .ArticleFamilies.AsNoTracking()
            .Where(x => x.ClinicId == clinic)
            .ToDictionaryAsync(x => x.Id, x => x.ParentId, ct);

    private async Task<ArticleFamily> FamilyAsync(Guid clinic, Guid id, CancellationToken ct) =>
        await db.ArticleFamilies.SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Id == id, ct)
        ?? throw new NotFoundException();

    private async Task<Article> ArticleAsync(Guid clinic, Guid id, int version, CancellationToken ct)
    {
        var article =
            await db.Articles.SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Id == id, ct)
            ?? throw new NotFoundException();
        return article.Version == version ? article : throw new StaleVersionException();
    }

    private async Task EnsureFamilyAsync(Guid clinic, Guid? family, CancellationToken ct)
    {
        if (
            family is not null
            && !await db.ArticleFamilies.AnyAsync(x => x.ClinicId == clinic && x.Id == family && x.Active, ct)
        )
            throw new NotFoundException();
    }

    private Task<Guid> OrganizationAsync(Guid clinic, CancellationToken ct) =>
        scope.RequireOrganizationIdAsync(clinic, ct);

    private void Audit(ClinicContext context, string action, Guid resource) =>
        db.AuditEntries.Add(new(context.ClinicId, context.ActorId, action, resource, clock.GetUtcNow()));

    private async Task Save(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }
    }

    private static ArticleFamilyView View(ArticleFamily x) =>
        new(x.Id, x.Version, x.Name, x.ParentId, x.SortOrder, x.Active, x.XdGroupId is not null);

    private static ArticleView View(Article x) =>
        new(
            x.Id,
            x.Version,
            x.Code,
            x.Name,
            x.Kind,
            x.Price,
            x.TaxRate,
            x.FamilyId,
            x.Active,
            x.Sellable,
            x.XdItemKey is not null
        );
}
