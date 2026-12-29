using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace GabineteFlow.Infrastructure.Integrations;

/// <summary>
///     Isolates cross-schema establishment suspension checks from tenant-plane repositories.
/// </summary>
internal static class AdminEstablishmentStatusReader
{
    // Suspension lives in the admin schema on the same database and the leader's update holds
    // FOR UPDATE on the establishment row until commit. FOR SHARE here waits for that commit and
    // then sees the new state; concurrent public writers share the lock and never block each other.
    // A missing row belongs to a standalone clinic, which cannot be suspended; read errors propagate.
    public static async Task RequireActiveAsync(ApplicationDbContext db, Guid clinic, CancellationToken ct)
    {
        await using var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(db.Database.GetDbConnection()).Options
        );
        if (db.Database.CurrentTransaction is { } transaction)
        {
            await admin.Database.UseTransactionAsync(transaction.GetDbTransaction(), ct);
        }

        var active = await admin
            .Establishments.AsNoTracking()
            .Where(x => x.Id == clinic)
            .ForShare()
            .Select(x => (bool?)x.Active)
            .SingleOrDefaultAsync(ct);
        if (active == false)
        {
            throw new NotFoundException();
        }
    }
}
