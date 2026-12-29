using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class PublicNewsRepository(ApplicationDbContext db) : IPublicNewsRepository
{
    public async Task<IReadOnlyList<PublicNews>> ListAsync(Guid clinic, CancellationToken ct)
    {
        return await db
            .PublicNews.AsNoTracking()
            .Where(x => x.ClinicId == clinic)
            .OrderByDescending(x => x.PublishedAt ?? x.CreatedAt)
            .ThenByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .ToListAsync(ct);
    }

    public Task<PublicNews?> GetAsync(Guid clinic, Guid id, CancellationToken ct)
    {
        return db.PublicNews.SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Id == id, ct);
    }

    public async Task AddAsync(
        PublicNews news,
        ClinicContext context,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        if (news.ClinicId != context.ClinicId)
        {
            throw new NotFoundException();
        }

        db.PublicNews.Add(news);
        // Technical identifiers only: news title and body never go to the audit trail.
        db.AuditEntries.Add(
            new AuditEntry(context.ClinicId, context.ActorId, "OnlineBooking.NewsCreated", news.Id, now)
        );
        await db.SaveChangesAsync(ct);
    }

    public async Task SaveAsync(
        PublicNews news,
        string auditAction,
        ClinicContext context,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        if (news.ClinicId != context.ClinicId)
        {
            throw new NotFoundException();
        }

        // Technical identifiers only: news title and body never go to the audit trail.
        db.AuditEntries.Add(new AuditEntry(context.ClinicId, context.ActorId, auditAction, news.Id, now));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }
    }
}
