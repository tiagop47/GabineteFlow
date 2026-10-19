using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Application.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Admin.Core.Services;

public sealed record ClinicAccountView(string UserId, string UserName, bool IsLeader, bool Locked);

/// <summary>
/// Support recovery for the accounts of one customer organization, used when nobody inside the organization can
/// reset a password (typically the leader). The platform owner never learns or chooses the final password: the
/// account gets a temporary one, shown once, that must be replaced at the next sign-in.
/// </summary>
public sealed class ClinicAccountService(AdminDbContext db, TimeProvider clock)
{
    private sealed class AccountRow
    {
        public string UserId { get; set; } = "";
        public string UserName { get; set; } = "";
        public bool Locked { get; set; }
    }

    public async Task<IReadOnlyList<ClinicAccountView>> ListAsync(Guid organizationId, CancellationToken ct)
    {
        var leaders = await db
            .OrganizationLeaders.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.Active)
            .Select(x => x.UserId)
            .ToListAsync(ct);
        var members = await db
            .EstablishmentAccesses.AsNoTracking()
            .Where(x => x.OrganizationId == organizationId && x.Active)
            .Select(x => x.UserId)
            .ToListAsync(ct);
        var ids = leaders.Concat(members).Distinct().ToArray();
        if (ids.Length == 0)
            return [];
        var rows = await db
            .Database.SqlQuery<AccountRow>(
                $"""
                SELECT "Id" AS "UserId", COALESCE("UserName", '') AS "UserName",
                       ("LockoutEnd" IS NOT NULL AND "LockoutEnd" > now()) AS "Locked"
                FROM public."AspNetUsers" WHERE "Id" = ANY({ids})
                """
            )
            .ToListAsync(ct);
        return rows
            .OrderByDescending(x => leaders.Contains(x.UserId))
            .ThenBy(x => x.UserName, StringComparer.OrdinalIgnoreCase)
            .Select(x => new ClinicAccountView(x.UserId, x.UserName, leaders.Contains(x.UserId), x.Locked))
            .ToList();
    }

    /// <returns>The temporary password and the account name, for one-time display.</returns>
    public async Task<(string UserName, string TemporaryPassword)> ResetPasswordAsync(
        string actorId,
        Guid organizationId,
        string userId,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Only accounts that belong to this organization, so one customer's page cannot reach another's users.
        var account =
            (await ListAsync(organizationId, ct)).SingleOrDefault(x => x.UserId == userId)
            ?? throw new AdminNotFoundException("Conta não encontrada nesta organização.");
        var temporary = PasswordPolicy.GenerateTemporary();
        var hash = new PasswordHasher<string>().HashPassword(userId, temporary);
        var stamp = Guid.NewGuid().ToString("N");
        // A long lockout is a deactivation by the leader: keep it. Only the failed-attempt lockout is lifted.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE public."AspNetUsers"
            SET "PasswordHash" = {hash}, "SecurityStamp" = {stamp}, "ConcurrencyStamp" = {Guid.NewGuid().ToString()},
                "AccessFailedCount" = 0,
                "LockoutEnd" = CASE WHEN "LockoutEnd" > now() + interval '1 day' THEN "LockoutEnd" ELSE NULL END
            WHERE "Id" = {userId}
            """,
            ct
        );
        var claim = PasswordPolicy.MustChangeClaim;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO public."AspNetUserClaims" ("UserId", "ClaimType", "ClaimValue")
            SELECT {userId}, {claim}, '1'
            WHERE NOT EXISTS (
                SELECT 1 FROM public."AspNetUserClaims" WHERE "UserId" = {userId} AND "ClaimType" = {claim})
            """,
            ct
        );
        db.CommercialAuditEntries.Add(
            new(
                Guid.NewGuid(),
                actorId,
                "Organization.AccountPasswordReset",
                "Organization",
                organizationId,
                null,
                clock.GetUtcNow()
            )
        );
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (account.UserName, temporary);
    }
}
