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
        var now = clock.GetUtcNow();
        var rows = await db
            .Accounts.AsNoTracking()
            .Where(x => ids.Contains(x.Id))
            .Select(x => new
            {
                UserId = x.Id,
                UserName = x.UserName ?? "",
                Locked = x.LockoutEnd != null && x.LockoutEnd > now,
            })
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
                .Subscriptions.Where(x => x.OrganizationId == organizationId)
                .ForUpdate()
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
        if (await db.Accounts.AnyAsync(x => x.NormalizedUserName == normalized, ct))
            throw new AdminConflictException("Esse utilizador já existe. Escolha outro.");

        var userId = Guid.NewGuid().ToString();
        var temporary = PasswordPolicy.GenerateTemporary();
        var hash = new PasswordHasher<string>().HashPassword(userId, temporary);
        db.Accounts.Add(
            new PlatformAccount
            {
                Id = userId,
                ClinicId = home,
                UserName = name,
                NormalizedUserName = normalized,
                PasswordHash = hash,
                SecurityStamp = Guid.NewGuid().ToString("N"),
                ConcurrencyStamp = Guid.NewGuid().ToString(),
                LockoutEnabled = true,
            }
        );
        db.AccountClaims.Add(
            new PlatformAccountClaim
            {
                UserId = userId,
                ClaimType = PasswordPolicy.MustChangeClaim,
                ClaimValue = "1",
            }
        );
        // The account exists before the leader row that points at it.
        await db.SaveChangesAsync(ct);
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
        // Locked so that a concurrent sign-in cannot overwrite the reset.
        var user = await db.Accounts.Where(x => x.Id == userId).ForUpdate().SingleAsync(ct);
        user.PasswordHash = hash;
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        user.ConcurrencyStamp = Guid.NewGuid().ToString();
        user.AccessFailedCount = 0;
        // A long lockout is a deactivation by the leader: keep it. Only the failed-attempt lockout is lifted.
        if (user.LockoutEnd is not { } end || end <= clock.GetUtcNow().AddDays(1))
            user.LockoutEnd = null;
        var claim = PasswordPolicy.MustChangeClaim;
        if (!await db.AccountClaims.AnyAsync(x => x.UserId == userId && x.ClaimType == claim, ct))
            db.AccountClaims.Add(
                new PlatformAccountClaim
                {
                    UserId = userId,
                    ClaimType = claim,
                    ClaimValue = "1",
                }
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
