using GabineteFlow.Admin.Core.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

/// <summary>Serialises what changes one clinic's cash day. Released when the transaction ends.</summary>
internal static class CashDayLock
{
    public static Task AcquireAsync(
        ApplicationDbContext db,
        Guid clinic,
        DateOnly day,
        CancellationToken ct
    ) => db.Database.AdvisoryLockAsync($"cash-day:{clinic:N}:{day:yyyyMMdd}", ct);
}
