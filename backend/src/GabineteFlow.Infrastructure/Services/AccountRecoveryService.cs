using System.Text;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Domain.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Services;

public sealed class AccountRecoveryService(
    ApplicationDbContext db,
    UserManager<AppUser> users,
    SignInManager<AppUser> signIn,
    TimeProvider clock,
    Tenancy.TenantDataScope tenantScope
) : IAccountRecoveryService
{
    public async Task<AccountResetResult> ResetPasswordAsync(
        ResetPasswordRequest request,
        CancellationToken ct
    )
    {
        string token;
        try
        {
            token = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(request.Token));
        }
        catch (FormatException)
        {
            return AccountResetResult.Invalid("A ligação é inválida ou expirou.");
        }

        // Anonymous request: no tenant is resolved, but the audit belongs to the user's own clinic.
        using var system = tenantScope.BeginSystem();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var user = await db
            .Users.FromSqlInterpolated(
                $"SELECT * FROM \"AspNetUsers\" WHERE \"Id\" = {request.UserId} FOR UPDATE"
            )
            .SingleOrDefaultAsync(ct);

        if (user is null || !user.EmailConfirmed || string.IsNullOrWhiteSpace(user.Email))
            return AccountResetResult.Invalid("Utilizador não encontrado ou sem email confirmado.");

        // Reload under the row lock so a concurrent reset cannot reuse a stale stamp.
        await db.Entry(user).ReloadAsync(ct);
        if (!user.EmailConfirmed || string.IsNullOrWhiteSpace(user.Email))
            return AccountResetResult.Invalid("Utilizador sem email confirmado.");

        var result = await users.ResetPasswordAsync(user, token, request.NewPassword);
        if (!result.Succeeded)
            return AccountResetResult.Invalid(
                "A palavra-passe não cumpre os requisitos de segurança ou o token é inválido."
            );

        db.AuditEntries.Add(
            new(
                user.ClinicId,
                user.Id,
                "Account.PasswordReset",
                Guid.TryParse(user.Id, out var id) ? id : user.ClinicId,
                clock.GetUtcNow()
            )
        );

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await signIn.SignOutAsync();

        return AccountResetResult.Success();
    }
}
