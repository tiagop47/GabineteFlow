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
        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            ct
        );
        try
        {
            var lockKey = $"article-import:{context.ClinicId:N}";
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))",
                ct
            );
            // SaveChanges reuses this tracked ownership row for every imported entity and audit entry.
            var ownership =
                await db
                    .ClinicOrganizations.AsTracking()
                    .SingleOrDefaultAsync(x => x.ClinicId == context.ClinicId, ct)
                ?? throw new NotFoundException();
            if (db.ScopedOrganizationId is { } organization && organization != ownership.OrganizationId)
                throw new NotFoundException();
            var families = await db
                .ArticleFamilies.Where(x => x.ClinicId == context.ClinicId)
                .ToListAsync(ct);
            var importedFamilies = families
                .Where(x => x.XdGroupId.HasValue)
                .ToDictionary(x => x.XdGroupId!.Value);
            var originalVersions = families.ToDictionary(x => x.Id, x => x.Version);
            var addedFamilies = new HashSet<Guid>();
            foreach (var source in catalog.Families)
            {
                if (importedFamilies.ContainsKey(source.Id))
                    continue;
                var family = ArticleFamily.FromXd(context.ClinicId, source.Id, source.Name, source.SortOrder);
                importedFamilies.Add(source.Id, family);
                families.Add(family);
                db.ArticleFamilies.Add(family);
                addedFamilies.Add(family.Id);
            }
            var parents = families.ToDictionary(x => x.Id, x => x.ParentId);
            foreach (var source in catalog.Families)
                parents[importedFamilies[source.Id].Id] = source.ParentId.HasValue
                    ? importedFamilies.TryGetValue(source.ParentId.Value, out var parent)
                        ? parent.Id
                        : throw new ConflictException("A família XD referencia uma família indisponível.")
                    : null;
            ValidateTree(parents);
            var updatedFamilies = 0;
            foreach (var source in catalog.Families)
            {
                var family = importedFamilies[source.Id];
                family.SyncFromXd(source.Name, source.Active, source.SortOrder);
                family.MoveTo(parents[family.Id], parents);
                if (addedFamilies.Contains(family.Id))
                    Audit(context, "ArticleFamily.ImportedFromXd", family.Id);
                else if (family.Version != originalVersions[family.Id])
                {
                    updatedFamilies++;
                    Audit(context, "ArticleFamily.UpdatedFromXd", family.Id);
                }
            }
            var articles = await db
                .Articles.Where(x => x.ClinicId == context.ClinicId && x.XdItemKey != null)
                .ToListAsync(ct);
            var byKey = articles.ToDictionary(x => x.XdItemKey!, StringComparer.OrdinalIgnoreCase);
            var seen = catalog.SeenArticleKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var discontinued =
                catalog.DiscontinuedArticleKeys?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
            var imported = 0;
            var updated = 0;
            var skipped = catalog.Skipped;
            foreach (var source in catalog.Articles)
            {
                Guid? familyId = null;
                if (source.FamilyId.HasValue)
                {
                    if (!importedFamilies.TryGetValue(source.FamilyId.Value, out var family))
                    {
                        skipped++;
                        continue;
                    }
                    familyId = family.Id;
                }
                try
                {
                    Rules.Text(source.Key, Article.MaxCodeLength, "Referência XD");
                    Rules.Text(source.Name, Article.MaxNameLength, "Artigo");
                    Rules.Price(source.Price);
                    Rules.TaxRate(source.TaxRate);
                    if (!Enum.IsDefined(source.Kind))
                        throw new DomainException("Tipo de artigo inválido.");
                }
                catch (DomainException)
                {
                    skipped++;
                    continue;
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
                    imported++;
                    Audit(context, "Article.ImportedFromXd", article.Id);
                }
                else if (
                    article.SyncFromXd(
                        source.Name,
                        source.Price,
                        source.TaxRate,
                        source.Kind,
                        familyId,
                        source.Discontinued
                    )
                )
                {
                    updated++;
                    Audit(context, "Article.UpdatedFromXd", article.Id);
                }
            }
            foreach (
                var article in articles.Where(x =>
                    !seen.Contains(x.XdItemKey!) || discontinued.Contains(x.XdItemKey!)
                )
            )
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
            if (imported + updated + addedFamilies.Count + updatedFamilies > 0)
                await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return new(imported, updated, addedFamilies.Count, updatedFamilies, skipped);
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
                    throw new ConflictException(
                        "A árvore de famílias XD não pode ser aplicada às famílias locais."
                    );
            }
        }
    }

    private void Audit(ClinicContext context, string action, Guid id) =>
        db.AuditEntries.Add(new(context.ClinicId, context.ActorId, action, id, clock.GetUtcNow()));
}
