using GabineteFlow.Admin.Core.Persistence;

namespace GabineteFlow.Infrastructure.Repositories;

/// <summary>
/// Serialises GDPR XD customer erasure against XD patient import/linking for one (OrganizationId, ConnectionId).
/// Released when the enclosing transaction ends.
/// </summary>
internal static class XdErasureLock
{
    public static Task AcquireAsync(
        ApplicationDbContext db,
        Guid organizationId,
        Guid connectionId,
        CancellationToken ct
    ) => db.Database.AdvisoryLockAsync($"xd-erasure:{organizationId:N}:{connectionId:N}", ct);
}
