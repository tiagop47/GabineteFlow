using System.Security.Cryptography;
using System.Text;
using GabineteFlow.Application.Abstractions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace GabineteFlow.Infrastructure;

public sealed class PatientPortalIdentity(
    ApplicationDbContext db,
    UserManager<AppUser> users,
    IDataProtectionProvider protection,
    IConfiguration configuration,
    TimeProvider clock
) : IPatientPortalIdentity
{
    private readonly IDataProtector emailProtector = protection.CreateProtector(
        "PatientPortal.Link.Email.v1"
    );

    public async Task<bool> IssueLinkAsync(Guid clinicId, string email, string token, CancellationToken ct)
    {
        var key = configuration["Communications:RecipientHashKey"];
        if (string.IsNullOrWhiteSpace(key) || key.Length < 32)
        {
            return false;
        }

        var now = clock.GetUtcNow();
        var hash = Convert.ToHexString(
            HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(key),
                Encoding.UTF8.GetBytes($"cooldown:{clinicId:N}:{users.NormalizeEmail(email)}")
            )
        );
        // The conditional upsert reserves the cooldown across requests and application instances.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var reserved =
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "PatientPortalLinks"
                    ("ClinicId", "ContactHash", "TokenHash", "ProtectedEmail", "ExpiresAt", "ResendAt")
                VALUES ({clinicId}, {hash}, NULL, NULL, {now.AddMinutes(1)}, {now.AddMinutes(1)})
                ON CONFLICT ("ClinicId", "ContactHash") DO UPDATE SET
                    "ExpiresAt" = EXCLUDED."ExpiresAt", "ResendAt" = EXCLUDED."ResendAt"
                WHERE "PatientPortalLinks"."ResendAt" <= {now}
                """,
                ct
            ) == 1;
        if (!reserved)
        {
            return false;
        }

        var digest = TokenHash(token);
        db.PatientPortalLinks.Add(
            new PatientPortalLink
            {
                ClinicId = clinicId,
                ContactHash = digest,
                TokenHash = digest,
                ProtectedEmail = emailProtector.Protect(email),
                ExpiresAt = now.AddMinutes(15),
                ResendAt = now,
            }
        );
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    public async Task<PatientPortalCredential?> RedeemLinkAsync(
        Guid clinicId,
        string token,
        CancellationToken ct
    )
    {
        var now = clock.GetUtcNow();
        var hash = TokenHash(token);
        var valid = db.PatientPortalLinks.Where(x =>
            x.ClinicId == clinicId && x.TokenHash == hash && x.ExpiresAt > now
        );
        var link = await valid.AsNoTracking().SingleOrDefaultAsync(ct);
        if (link?.ProtectedEmail is not { } protectedEmail)
        {
            return null;
        }

        string email;
        try
        {
            email = emailProtector.Unprotect(protectedEmail);
        }
        catch (CryptographicException)
        {
            return null;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (
            await valid.ExecuteUpdateAsync(
                x =>
                    x.SetProperty(p => p.TokenHash, (string?)null)
                        .SetProperty(p => p.ProtectedEmail, (string?)null),
                ct
            ) != 1
        )
        {
            return null;
        }

        var key = configuration["Communications:RecipientHashKey"];
        if (string.IsNullOrWhiteSpace(key) || key.Length < 32)
        {
            return null;
        }

        var username = AccountName(clinicId, email, key);
        // Two live links for the same new mailbox may be redeemed simultaneously.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({username}, 0))",
            ct
        );
        var user = await users.FindByNameAsync(username);
        if (user is null)
        {
            // Legacy account ownership cannot be inferred from a case-folded address.
            user = new AppUser
            {
                UserName = username,
                ClinicId = clinicId,
                EmailConfirmed = true,
            };
            if (
                !(await users.CreateAsync(user)).Succeeded
                || !(await users.AddToRoleAsync(user, IPatientPortalIdentity.Role)).Succeeded
            )
            {
                throw new InvalidOperationException("Não foi possível criar a conta do portal.");
            }
        }

        if (user.ClinicId != clinicId || !await IsPatientAsync(user) || await users.IsLockedOutAsync(user))
        {
            return null;
        }

        await transaction.CommitAsync(ct);
        return new PatientPortalCredential(user.Id, user.SecurityStamp!, CanonicalEmail(email));
    }

    public async Task<bool> IsCurrentAsync(Guid clinicId, string userId, string securityStamp)
    {
        var user = await users.FindByIdAsync(userId);
        return user is not null
            && user.ClinicId == clinicId
            && user.UserName?.StartsWith("portal-v2-", StringComparison.Ordinal) == true
            && user.SecurityStamp == securityStamp
            && await IsPatientAsync(user)
            && !await users.IsLockedOutAsync(user);
    }

    private static string TokenHash(string token)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    internal static string CanonicalEmail(string email)
    {
        var separator = email.LastIndexOf('@');
        return separator < 0 ? email : email[..(separator + 1)] + email[(separator + 1)..].ToLowerInvariant();
    }

    internal static string AccountName(Guid clinicId, string email, string key)
    {
        var mailbox = CanonicalEmail(email);
        var hash = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(key),
            Encoding.UTF8.GetBytes($"account:{clinicId:N}:{mailbox}")
        );
        return $"portal-v2-{Convert.ToHexString(hash)}";
    }

    private async Task<bool> IsPatientAsync(AppUser user)
    {
        return user.EmailConfirmed
            && !user.TwoFactorEnabled
            && !string.IsNullOrEmpty(user.SecurityStamp)
            && (await users.GetRolesAsync(user)) is [IPatientPortalIdentity.Role];
    }
}
