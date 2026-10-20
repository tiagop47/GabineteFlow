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
        return rows.OrderByDescending(x => leaders.Contains(x.UserId))
            .ThenBy(x => x.UserName, StringComparer.OrdinalIgnoreCase)
            .Select(x => new ClinicAccountView(x.UserId, x.UserName, leaders.Contains(x.UserId), x.Locked))
            .ToList();
    }

    /// <summary>
    /// Creates the organization's first account, its leader, with a temporary password that must be replaced at the
    /// first sign-in. Leadership already grants every establishment of the organization, so no access row is added.
    /// Joins the caller's transaction when there is one, so creating the organization and its leader is atomic.
    /// </summary>
    /// <returns>The account name and the temporary password, for one-time display.</returns>
    public async Task<(string UserName, string TemporaryPassword)> ProvisionLeaderAsync(
        string actorId,
        Guid organizationId,
        string? userName,
        CancellationToken ct
    )
    {
        var name = userName?.Trim() ?? "";
        if (
            name.Length is < 3 or > 100
            || !name.All(c => char.IsAsciiLetterOrDigit(c) || "-._@+".Contains(c))
        )
            throw new AdminDomainException(
                "O utilizador do líder deve ter 3 a 100 caracteres: letras sem acentos, números e - . _ @ +"
            );
        await using var ownTransaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        var subscription =
            await db
                .Subscriptions.FromSqlInterpolated(
                    $"SELECT * FROM admin.subscriptions WHERE \"OrganizationId\" = {organizationId} FOR UPDATE"
                )
                .SingleOrDefaultAsync(ct)
            ?? throw new AdminNotFoundException("Organização não encontrada.");
        if (await db.OrganizationLeaders.AnyAsync(x => x.OrganizationId == organizationId && x.Active, ct))
            throw new AdminConflictException("Esta empresa já tem líder.");
        if (
            await OrganizationSeats.ActiveUserIds(db, organizationId).CountAsync(ct)
            >= subscription.MaxActiveUsers
        )
            throw new AdminConflictException("Foi atingido o limite de utilizadores ativos da organização.");
        // Identity requires a home establishment; the oldest active one is the organization's first.
        var home =
            await db
                .Establishments.Where(x => x.OrganizationId == organizationId && x.Active)
                .OrderBy(x => x.CreatedAt)
                .Select(x => (Guid?)x.Id)
                .FirstOrDefaultAsync(ct)
            ?? throw new AdminConflictException("A empresa não tem nenhum gabinete ativo.");
        var normalized = name.ToUpperInvariant();
        if (
            await db
                .Database.SqlQuery<string>(
                    $"""SELECT "Id" AS "Value" FROM public."AspNetUsers" WHERE "NormalizedUserName" = {normalized}"""
                )
                .AnyAsync(ct)
        )
            throw new AdminConflictException("Esse utilizador já existe. Escolha outro.");

        var userId = Guid.NewGuid().ToString();
        var temporary = PasswordPolicy.GenerateTemporary();
        var hash = new PasswordHasher<string>().HashPassword(userId, temporary);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO public."AspNetUsers" ("Id", "ClinicId", "UserName", "NormalizedUserName", "EmailConfirmed",
                "PasswordHash", "SecurityStamp", "ConcurrencyStamp", "PhoneNumberConfirmed", "TwoFactorEnabled",
                "LockoutEnabled", "AccessFailedCount")
            VALUES ({userId}, {home}, {name}, {normalized}, false, {hash}, {Guid.NewGuid().ToString("N")},
                {Guid.NewGuid().ToString()}, false, false, true, 0)
            """,
            ct
        );
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO public."AspNetUserClaims" ("UserId", "ClaimType", "ClaimValue")
            VALUES ({userId}, {PasswordPolicy.MustChangeClaim}, '1')
            """,
            ct
        );
        db.OrganizationLeaders.Add(new(organizationId, userId));
        db.CommercialAuditEntries.Add(
            new(
                Guid.NewGuid(),
                actorId,
                "Organization.LeaderProvisioned",
                "Organization",
                organizationId,
                $"UserName={name}",
                clock.GetUtcNow()
            )
        );
        await db.SaveChangesAsync(ct);
        if (ownTransaction is not null)
            await ownTransaction.CommitAsync(ct);
        return (name, temporary);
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
