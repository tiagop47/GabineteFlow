using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

/// <summary>Serialises what changes one clinic's cash day. Released when the transaction ends.</summary>
internal static class CashDayLock
{
    public static async Task AcquireAsync(
        ApplicationDbContext db,
        Guid clinic,
        DateOnly day,
        CancellationToken ct
    )
    {
        var key = $"cash-day:{clinic:N}:{day:yyyyMMdd}";
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))",
            ct
        );
    }
}
