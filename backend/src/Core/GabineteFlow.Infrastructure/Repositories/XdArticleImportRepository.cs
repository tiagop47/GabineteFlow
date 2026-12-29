using System.Data;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class XdArticleImportRepository(ApplicationDbContext db, TimeProvider clock)
    : IXdArticleImportRepository
{
    public async Task<XdArticleImportResult> ImportAsync(
        ClinicContext context,
        XdArticleCatalog catalog,
        CancellationToken ct
    )
    {
        // A waiter must read the tree committed by the previous lock holder, not a pre-lock snapshot.
        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            ct
        );
        try
        {
            await ArticleCatalogLock.AcquireAsync(db, context.ClinicId, ct);
            // SaveChanges reuses this tracked ownership row for every imported entity and audit entry.
            _ =
                await db
                    .ClinicOrganizations.AsTracking()
                    .SingleOrDefaultAsync(x => x.ClinicId == context.ClinicId, ct)
                ?? throw new NotFoundException();
            var families = await ImportFamiliesAsync(context, catalog, ct);
            var articles = await ImportArticlesAsync(context, catalog, families.ByXdGroupId, ct);
            if (families.Changed || articles.Changed)
            {
                await db.SaveChangesAsync(ct);
            }

            await transaction.CommitAsync(ct);
            return new XdArticleImportResult(
                articles.Imported,
                articles.Updated,
                families.Added,
                families.Updated,
                articles.Skipped
            );
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("O catálogo mudou durante a importação. Atualize e repita.");
        }
        catch (PostgresException ex)
            when (ex.SqlState
                    is PostgresErrorCodes.SerializationFailure
                        or PostgresErrorCodes.DeadlockDetected
            )
        {
            throw new ConflictException("O catálogo mudou durante a importação. Atualize e repita.");
        }
        catch (DbUpdateException ex)
            when (ex.InnerException
                    is PostgresException
                    {
                        SqlState: PostgresErrorCodes.SerializationFailure
                            or PostgresErrorCodes.UniqueViolation
                    }
            )
        {
            throw new ConflictException("O catálogo mudou durante a importação. Atualize e repita.");
        }
    }

    private async Task<FamilyImport> ImportFamiliesAsync(
        ClinicContext context,
        XdArticleCatalog catalog,
        CancellationToken ct
    )
    {
        var families = await db.ArticleFamilies.Where(x => x.ClinicId == context.ClinicId).ToListAsync(ct);
        var byXdGroupId = families.Where(x => x.XdGroupId.HasValue).ToDictionary(x => x.XdGroupId!.Value);
        var originalVersions = families.ToDictionary(x => x.Id, x => x.Version);
        var added = new HashSet<Guid>();
        foreach (var source in catalog.Families)
        {
            if (byXdGroupId.ContainsKey(source.Id))
            {
                continue;
            }

            var family = ArticleFamily.FromXd(context.ClinicId, source.Id, source.Name, source.SortOrder);
            byXdGroupId.Add(source.Id, family);
            families.Add(family);
            db.ArticleFamilies.Add(family);
            added.Add(family.Id);
        }

        var parents = families.ToDictionary(x => x.Id, x => x.ParentId);
        foreach (var source in catalog.Families)
        {
            parents[byXdGroupId[source.Id].Id] = source.ParentId.HasValue
                ? byXdGroupId.TryGetValue(source.ParentId.Value, out var parent)
                    ? parent.Id
                    : throw new ConflictException("A família XD referencia uma família indisponível.")
                : null;
        }

        ValidateTree(parents);
        var updated = 0;
        foreach (var source in catalog.Families)
        {
            var family = byXdGroupId[source.Id];
            family.SyncFromXd(source.Name, source.Active, source.SortOrder);
            family.MoveTo(parents[family.Id], parents);
            if (added.Contains(family.Id))
            {
                Audit(context, "ArticleFamily.ImportedFromXd", family.Id);
            }
            else if (family.Version != originalVersions[family.Id])
            {
                updated++;
                Audit(context, "ArticleFamily.UpdatedFromXd", family.Id);
            }
        }

        return new FamilyImport(byXdGroupId, added.Count, updated, added.Count + updated > 0);
    }

    private async Task<ArticleImport> ImportArticlesAsync(
        ClinicContext context,
        XdArticleCatalog catalog,
        IReadOnlyDictionary<int, ArticleFamily> familiesByXdGroupId,
        CancellationToken ct
    )
    {
        var articles = await db
            .Articles.Where(x => x.ClinicId == context.ClinicId && x.XdItemKey != null)
            .ToListAsync(ct);
        var byKey = articles.ToDictionary(x => x.XdItemKey!, StringComparer.OrdinalIgnoreCase);
        var seen = catalog.SeenArticleKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var discontinued = catalog.DiscontinuedArticleKeys?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        var imported = 0;
        var updated = 0;
        var skipped = catalog.Skipped;
        foreach (var source in catalog.Articles)
        {
            switch (SyncCatalogArticle(context, source, familiesByXdGroupId, seen, byKey))
            {
                case ArticleSync.Imported:
                    imported++;
                    break;
                case ArticleSync.Updated:
                    updated++;
                    break;
                case ArticleSync.Skipped:
                    skipped++;
                    break;
            }
        }

        updated += DiscontinueMissingArticles(context, articles, seen, discontinued);
        return new ArticleImport(imported, updated, skipped, imported + updated > 0);
    }

    private ArticleSync SyncCatalogArticle(
        ClinicContext context,
        XdCatalogArticle source,
        IReadOnlyDictionary<int, ArticleFamily> familiesByXdGroupId,
        HashSet<string> seen,
        Dictionary<string, Article> byKey
    )
    {
        if (!TryFamilyId(source, familiesByXdGroupId, out var familyId) || !IsValidXdArticle(source))
        {
            return ArticleSync.Skipped;
        }

        seen.Add(source.Key);
        if (!byKey.TryGetValue(source.Key, out var article))
        {
            article = Article.FromXd(
                context.ClinicId,
                source.Key,
                source.Name,
                source.Price,
                source.TaxRate,
                source.Kind,
                familyId,
                source.Discontinued
            );
            db.Articles.Add(article);
            byKey.Add(source.Key, article);
            Audit(context, "Article.ImportedFromXd", article.Id);
            return ArticleSync.Imported;
        }

        if (
            !article.SyncFromXd(
                source.Name,
                source.Price,
                source.TaxRate,
                source.Kind,
                familyId,
                source.Discontinued
            )
        )
        {
            return ArticleSync.Unchanged;
        }

        Audit(context, "Article.UpdatedFromXd", article.Id);
        return ArticleSync.Updated;
    }

    private static bool TryFamilyId(
        XdCatalogArticle source,
        IReadOnlyDictionary<int, ArticleFamily> familiesByXdGroupId,
        out Guid? familyId
    )
    {
        familyId = null;
        if (!source.FamilyId.HasValue)
        {
            return true;
        }

        if (!familiesByXdGroupId.TryGetValue(source.FamilyId.Value, out var family))
        {
            return false;
        }

        familyId = family.Id;
        return true;
    }

    private static bool IsValidXdArticle(XdCatalogArticle source)
    {
        try
        {
            Rules.Text(source.Key, Article.MaxCodeLength, "Referência XD");
            Rules.Text(source.Name, Article.MaxNameLength, "Artigo");
            Rules.Price(source.Price);
            Rules.TaxRate(source.TaxRate);
            if (!Enum.IsDefined(source.Kind))
            {
                throw new DomainException("Tipo de artigo inválido.");
            }

            return true;
        }
        catch (DomainException)
        {
            return false;
        }
    }

    private int DiscontinueMissingArticles(
        ClinicContext context,
        List<Article> articles,
        HashSet<string> seen,
        HashSet<string> discontinued
    )
    {
        var updated = 0;
        foreach (
            var article in articles.Where(x =>
                !seen.Contains(x.XdItemKey!) || discontinued.Contains(x.XdItemKey!)
            )
        )
        {
            if (
                article.SyncFromXd(
                    article.Name,
                    article.Price,
                    article.TaxRate,
                    article.Kind,
                    article.FamilyId,
                    true
                )
            )
            {
                updated++;
                Audit(context, "Article.DiscontinuedFromXd", article.Id);
            }
        }

        return updated;
    }

    private static void ValidateTree(IReadOnlyDictionary<Guid, Guid?> parents)
    {
        foreach (var id in parents.Keys)
        {
            var path = new HashSet<Guid>();
            for (Guid? current = id; current.HasValue; )
            {
                if (
                    !path.Add(current.Value)
                    || path.Count > ArticleFamily.MaxDepth
                    || !parents.TryGetValue(current.Value, out current)
                )
                {
                    throw new ConflictException(
                        "A árvore de famílias XD não pode ser aplicada às famílias locais."
                    );
                }
            }
        }
    }

    private void Audit(ClinicContext context, string action, Guid id)
    {
        db.AuditEntries.Add(new AuditEntry(context.ClinicId, context.ActorId, action, id, clock.GetUtcNow()));
    }

    private enum ArticleSync
    {
        Skipped,
        Unchanged,
        Imported,
        Updated,
    }

    private sealed record FamilyImport(
        IReadOnlyDictionary<int, ArticleFamily> ByXdGroupId,
        int Added,
        int Updated,
        bool Changed
    );

    private sealed record ArticleImport(int Imported, int Updated, int Skipped, bool Changed);
}
