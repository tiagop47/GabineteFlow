using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Signing;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Services;

public sealed class DocumentTemplateService(ApplicationDbContext db, TimeProvider clock)
    : IDocumentTemplateService
{
    private const string SystemActor = "system";

    private const string DefaultTitle = SigningPolicy.DefaultRgpdTitle;
    private const string DefaultBody = SigningPolicy.DefaultRgpdBody;

    private static readonly IReadOnlyList<DocumentTemplateOption> DefaultOptions =
        SigningPolicy.DefaultRgpdOptions;

    // ---------------------------------------------------------------- templates

    public async Task<IReadOnlyList<DocumentTemplateView>> ListTemplatesAsync(
        EstablishmentExecutionContext tenant,
        DocumentKind? kind,
        CancellationToken ct
    )
    {
        if (kind is not (null or DocumentKind.RgpdMarketingConsent))
        {
            return [];
        }

        await EnsureDefaultTemplateAsync(tenant.OrganizationId, ct);
        var rows = await db
            .DocumentTemplateVersions.AsNoTracking()
            .Where(x =>
                x.OrganizationId == tenant.OrganizationId
                && x.Kind == DocumentKind.RgpdMarketingConsent
                && x.Status == DocumentTemplateStatus.Published
            )
            .OrderBy(x => x.TemplateKey)
            .ToListAsync(ct);
        return rows.Select(TemplateView).ToList();
    }

    public async Task<DocumentTemplateView> PublishTemplateAsync(
        EstablishmentExecutionContext tenant,
        string templateKey,
        PublishDocumentTemplate request,
        CancellationToken ct
    )
    {
        RequireLeader(tenant);
        if (templateKey != SigningDocumentRenderer.RgpdMarketingKey)
        {
            throw new NotFoundException();
        }

        var options = SigningDocumentRenderer.ValidateRgpdMarketingOptions(request.Options);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.AdvisoryLockAsync($"document-template:{tenant.OrganizationId}:{templateKey}", ct);
        var now = clock.GetUtcNow();
        var current = await db
            .DocumentTemplateVersions.Where(x =>
                x.OrganizationId == tenant.OrganizationId
                && x.TemplateKey == templateKey
                && x.Status == DocumentTemplateStatus.Published
            )
            .ToListAsync(ct);
        var revision =
            await db
                .DocumentTemplateVersions.Where(x =>
                    x.OrganizationId == tenant.OrganizationId && x.TemplateKey == templateKey
                )
                .MaxAsync(x => (int?)x.Revision, ct)
            ?? 0;
        var published = new DocumentTemplateVersion(
            tenant.OrganizationId,
            templateKey,
            DocumentKind.RgpdMarketingConsent,
            revision + 1,
            request.Title ?? "",
            request.BodyText ?? "",
            SigningDocumentRenderer.TemplateOptionsJson(options),
            now,
            tenant.UserId
        );
        foreach (var row in current)
        {
            row.Retire(now);
        }

        // Retire first: the filtered unique index allows one published revision.
        await db.SaveChangesAsync(ct);
        db.DocumentTemplateVersions.Add(published);
        db.AuditEntries.Add(
            new AuditEntry(
                tenant.EstablishmentId,
                tenant.UserId,
                "DocumentTemplate.Published",
                published.Id,
                now
            )
        );
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return TemplateView(published);
    }

    private static void RequireLeader(EstablishmentExecutionContext tenant)
    {
        SigningPolicy.RequireLeader(tenant);
    }

    internal async Task EnsureDefaultTemplateAsync(Guid organizationId, CancellationToken ct)
    {
        var key = SigningDocumentRenderer.RgpdMarketingKey;
        if (
            await db.DocumentTemplateVersions.AnyAsync(
                x => x.OrganizationId == organizationId && x.TemplateKey == key,
                ct
            )
        )
        {
            return;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.AdvisoryLockAsync($"document-template:{organizationId}:{key}", ct);
        if (
            await db.DocumentTemplateVersions.AnyAsync(
                x => x.OrganizationId == organizationId && x.TemplateKey == key,
                ct
            )
        )
        {
            return;
        }

        // Seeded through the service on first use: a provisional text the leader replaces by publishing.
        db.DocumentTemplateVersions.Add(
            new DocumentTemplateVersion(
                organizationId,
                key,
                DocumentKind.RgpdMarketingConsent,
                1,
                DefaultTitle,
                DefaultBody,
                SigningDocumentRenderer.TemplateOptionsJson(DefaultOptions),
                clock.GetUtcNow(),
                SystemActor
            )
        );
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private static DocumentTemplateView TemplateView(DocumentTemplateVersion x)
    {
        return new DocumentTemplateView(
            x.Id,
            x.TemplateKey,
            x.Kind,
            x.Revision,
            x.Title,
            x.BodyText,
            SigningDocumentRenderer.ParseTemplateOptions(x.OptionsJson),
            x.Status,
            x.PublishedAtUtc
        );
    }
}
