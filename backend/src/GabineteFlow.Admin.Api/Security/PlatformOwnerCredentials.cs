using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Application.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Admin.Api.Security;

public sealed class PlatformOwnerCredentials(AdminDbContext db, TimeProvider clock)
{
    public const string Scheme = "PlatformOwner";

    // Used only by the offline hash generation tool; authentication uses the persisted account ID.
    public const string OwnerId = "platform-owner";
    private readonly PasswordHasher<string> hasher = new();

    public static string Stamp(PlatformAdministrator account) =>
        Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(account.SecurityStamp + "\0" + account.PasswordHash))
        );

    public async Task<PlatformAdministrator?> AuthenticateAsync(
        string? username,
        string? password,
        CancellationToken ct = default
    )
    {
        if (
            string.IsNullOrWhiteSpace(username)
            || username.Length > 256
            || password is null
            || password.Length is < 1 or > 512
        )
            return null;
        var normalized = username.Trim().ToUpperInvariant();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Serialize attempts across all instances, including the fifth failure and a concurrent valid login.
        var account = await db
            .PlatformAdministrators.FromSqlInterpolated(
                $"SELECT * FROM admin.platform_administrators WHERE \"NormalizedUsername\" = {normalized} FOR UPDATE"
            )
            .SingleOrDefaultAsync(ct);
        var now = clock.GetUtcNow();
        if (account is null || !account.Active || account.LockoutEnd > now)
            return null;
        PasswordVerificationResult verified;
        try
        {
            verified = hasher.VerifyHashedPassword(account.Id.ToString(), account.PasswordHash, password);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            verified = PasswordVerificationResult.Failed;
        }
        if (verified == PasswordVerificationResult.Failed)
        {
            account.AccessFailedCount++;
            if (account.AccessFailedCount >= 5)
            {
                account.LockoutEnd = now.AddMinutes(15);
                account.AccessFailedCount = 0;
            }
            Audit(account, "PlatformAdmin.LoginFailed", now);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return null;
        }
        account.AccessFailedCount = 0;
        account.LockoutEnd = null;
        account.LastLoginAt = now;
        if (verified == PasswordVerificationResult.SuccessRehashNeeded)
            account.PasswordHash = hasher.HashPassword(account.Id.ToString(), password);
        Audit(account, "PlatformAdmin.LoginSucceeded", now);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return account;
    }

    public async Task<bool> ValidateAsync(ClaimsPrincipal? principal, CancellationToken ct = default)
    {
        if (!Guid.TryParse(principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id))
            return false;
        var account = await db
            .PlatformAdministrators.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == id, ct);
        return account is { Active: true }
            && !(account.LockoutEnd > clock.GetUtcNow())
            && principal!.FindFirstValue("owner_stamp") == Stamp(account);
    }

    public static ClaimsPrincipal Principal(PlatformAdministrator account) =>
        new(
            new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, account.Id.ToString()),
                    new Claim(ClaimTypes.Name, account.Username),
                    new Claim(ClaimTypes.Role, Scheme),
                    new Claim("owner_stamp", Stamp(account)),
                ],
                Scheme
            )
        );

    /// <summary>
    /// The administrator replaces their own password after confirming the current one. A wrong current password
    /// counts towards the same lockout as a failed login; success rotates the stamp, ending every other session.
    /// </summary>
    public async Task<PlatformAdministrator?> ChangePasswordAsync(
        Guid accountId,
        string? current,
        string? next,
        CancellationToken ct = default
    )
    {
        if (
            string.IsNullOrEmpty(current)
            || current.Length > PasswordPolicy.MaximumLength
            || !PasswordPolicy.IsStrong(next)
            || next == current
        )
            return null;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var account = await db
            .PlatformAdministrators.FromSqlInterpolated(
                $"SELECT * FROM admin.platform_administrators WHERE \"Id\" = {accountId} FOR UPDATE"
            )
            .SingleOrDefaultAsync(ct);
        var now = clock.GetUtcNow();
        if (account is null || !account.Active || account.LockoutEnd > now)
            return null;
        if (
            hasher.VerifyHashedPassword(account.Id.ToString(), account.PasswordHash, current)
            == PasswordVerificationResult.Failed
        )
        {
            if (++account.AccessFailedCount >= 5)
            {
                account.LockoutEnd = now.AddMinutes(15);
                account.AccessFailedCount = 0;
            }
            Audit(account, "PlatformAdmin.PasswordChangeFailed", now);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return null;
        }
        account.PasswordHash = hasher.HashPassword(account.Id.ToString(), next!);
        account.SecurityStamp = Guid.NewGuid().ToString("N");
        account.AccessFailedCount = 0;
        Audit(account, "PlatformAdmin.PasswordChanged", now);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return account;
    }

    /// <summary>
    /// Operator recovery with shell access to the server (<c>--reset-admin-password</c>): installs a new hash for an
    /// existing administrator, clears the lockout and ends every session. Never reachable over HTTP.
    /// </summary>
    public async Task<bool> ResetFromServerAsync(string username, string hash, CancellationToken ct = default)
    {
        if (hash.Length is < 20 or > 1024)
            throw new InvalidOperationException("Invalid administrator provisioning configuration.");
        _ = hasher.VerifyHashedPassword(OwnerId, hash, Guid.NewGuid().ToString());
        var normalized = username.Trim().ToUpperInvariant();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var account = await db
            .PlatformAdministrators.FromSqlInterpolated(
                $"SELECT * FROM admin.platform_administrators WHERE \"NormalizedUsername\" = {normalized} FOR UPDATE"
            )
            .SingleOrDefaultAsync(ct);
        if (account is null)
            return false;
        var now = clock.GetUtcNow();
        account.PasswordHash = hash;
        account.SecurityStamp = Guid.NewGuid().ToString("N");
        account.Active = true;
        account.AccessFailedCount = 0;
        account.LockoutEnd = null;
        Audit(account, "PlatformAdmin.PasswordResetFromServer", now);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    // Explicit, one-time provisioning. Never called during ordinary startup or login.
    public async Task<bool> ProvisionAsync(string username, string hash, CancellationToken ct = default)
    {
        username = username.Trim();
        if (username.Length is < 1 or > 256 || hash.Length is < 20 or > 1024)
            throw new InvalidOperationException("Invalid administrator provisioning configuration.");
        // Validate the format without needing or exposing the original password.
        _ = hasher.VerifyHashedPassword(OwnerId, hash, Guid.NewGuid().ToString());
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(714290039)", ct);
        if (await db.PlatformAdministrators.AnyAsync(ct))
            return false;
        var now = clock.GetUtcNow();
        var account = new PlatformAdministrator
        {
            Username = username,
            NormalizedUsername = username.ToUpperInvariant(),
            PasswordHash = hash,
            CreatedAt = now,
        };
        db.PlatformAdministrators.Add(account);
        Audit(account, "PlatformAdmin.Provisioned", now);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    /// <summary>
    /// Development only (ADMIN_DEV_PASSWORD in the repository .env): makes the owner account exist with that password.
    /// Nothing changes while the stored hash already matches, so restarts do not end sessions.
    /// </summary>
    public async Task EnsureDevelopmentPasswordAsync(
        string username,
        string password,
        CancellationToken ct = default
    )
    {
        var normalized = username.Trim().ToUpperInvariant();
        var account = await db
            .PlatformAdministrators.AsNoTracking()
            .SingleOrDefaultAsync(x => x.NormalizedUsername == normalized, ct);
        if (
            account is not null
            && hasher.VerifyHashedPassword(account.Id.ToString(), account.PasswordHash, password)
                != PasswordVerificationResult.Failed
        )
            return;
        var hash = hasher.HashPassword(OwnerId, password);
        if (account is null)
            await ProvisionAsync(username, hash, ct);
        else
            await ResetFromServerAsync(username, hash, ct);
    }

    private void Audit(PlatformAdministrator account, string action, DateTimeOffset now) =>
        db.CommercialAuditEntries.Add(
            new CommercialAuditEntry(
                Guid.NewGuid(),
                account.Id.ToString(),
                action,
                "PlatformAdministrator",
                account.Id,
                null,
                now
            )
        );

    public static int WritePasswordHash()
    {
        string password;
        if (Console.IsInputRedirected)
            password = Console.ReadLine() ?? "";
        else
        {
            Console.Error.Write("Password do proprietário (entrada oculta): ");
            var value = new StringBuilder();
            ConsoleKeyInfo key;
            while ((key = Console.ReadKey(intercept: true)).Key != ConsoleKey.Enter)
            {
                if (key.Key == ConsoleKey.Backspace && value.Length > 0)
                    value.Length--;
                else if (!char.IsControl(key.KeyChar))
                    value.Append(key.KeyChar);
            }
            Console.Error.WriteLine();
            password = value.ToString();
        }
        if (!PasswordPolicy.IsStrong(password))
        {
            Console.Error.WriteLine(
                "Use uma password com 12 a 512 caracteres, maiúscula, minúscula, número e símbolo."
            );
            return 1;
        }
        Console.WriteLine(new PasswordHasher<string>().HashPassword(OwnerId, password));
        return 0;
    }
}
