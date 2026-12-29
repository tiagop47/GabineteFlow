using GabineteFlow.Persistence.Postgres;

namespace GabineteFlow.Infrastructure.Repositories;

/// <summary>Serialises family-tree reads and writes, including XD imports, until the transaction ends.</summary>
internal static class ArticleCatalogLock
{
    public static Task AcquireAsync(ApplicationDbContext db, Guid clinic, CancellationToken ct)
    {
        return db.Database.AdvisoryLockAsync($"article-import:{clinic:N}", ct);
    }
}
