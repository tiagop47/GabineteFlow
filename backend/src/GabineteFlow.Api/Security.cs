using System.Security.Claims;
using GabineteFlow.Application.Security;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace GabineteFlow.Api;

public sealed class ClinicClaimsFactory(
    UserManager<AppUser> users,
    RoleManager<IdentityRole> roles,
    IOptions<IdentityOptions> options
) : UserClaimsPrincipalFactory<AppUser, IdentityRole>(users, roles, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(AppUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new("clinic_id", user.ClinicId.ToString()));
        return identity;
    }
}

/// <summary>Enforces PasswordPolicy for clinic accounts: Identity has no rule for a minimum number of digits.</summary>
public sealed class PasswordPolicyValidator : IPasswordValidator<AppUser>
{
    public Task<IdentityResult> ValidateAsync(UserManager<AppUser> manager, AppUser user, string? password) =>
        Task.FromResult(
            PasswordPolicy.IsStrong(password)
                ? IdentityResult.Success
                : IdentityResult.Failed(
                    new IdentityError
                    {
                        Code = "PasswordPolicy",
                        Description =
                            $"Mínimo {PasswordPolicy.MinimumLength} caracteres, com uma maiúscula e {PasswordPolicy.MinimumDigits} números.",
                    }
                )
        );
}
