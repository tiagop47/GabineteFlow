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

public static class Setup
{
    public static async Task BootstrapAsync(
        IServiceProvider services,
        IConfiguration config,
        Guid clinicId,
        bool onlyWhenEmpty = false,
        Func<string>? initialPassword = null
    )
    {
        await using var scope = services.CreateAsyncScope();
        if (scope.ServiceProvider.GetRequiredService<IConfiguration>().GetValue<bool>("Tenancy:Enabled"))
            throw new InvalidOperationException("Use explicit organization provisioning in tenant mode.");
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        // Serialize first-run setup across processes. Never reset or add a default account to an existing installation.
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(714290031)");
        if (onlyWhenEmpty && await db.Users.AnyAsync())
            return;
        var name =
            config["Setup:Username"]
            ?? (onlyWhenEmpty ? "admin" : throw new InvalidOperationException("Configure Setup__Username."));
        var password =
            config["Setup:Password"]
            ?? (onlyWhenEmpty ? initialPassword?.Invoke() : null)
            ?? throw new InvalidOperationException("Configure Setup__Password.");
        var role = onlyWhenEmpty ? "Admin" : config["Setup:Role"] ?? "Admin";
        if (role is not ("Admin" or "Reception" or "Practitioner"))
            throw new InvalidOperationException("Papel inválido.");
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        if (await users.FindByNameAsync(name) is not null)
            throw new InvalidOperationException("Utilizador existente; a password não foi alterada.");
        if (clinicId == Guid.Empty)
        {
            var firstClinic = await db.Clinics.FirstOrDefaultAsync();
            if (firstClinic is not null)
            {
                clinicId = firstClinic.Id;
            }
            else
            {
                clinicId = Guid.NewGuid();
                var zone = config["Clinic:TimeZone"] ?? "Europe/Lisbon";
                _ = TimeZoneInfo.FindSystemTimeZoneById(zone);
                db.Clinics.Add(new(clinicId, config["Clinic:Name"] ?? "Gabinete", zone));
                await db.SaveChangesAsync();
            }
        }
        else if (await db.Clinics.FindAsync(clinicId) is null)
        {
            var zone = config["Clinic:TimeZone"] ?? "Europe/Lisbon";
            _ = TimeZoneInfo.FindSystemTimeZoneById(zone);
            db.Clinics.Add(new(clinicId, config["Clinic:Name"] ?? "Gabinete", zone));
            await db.SaveChangesAsync();
        }

        // Explicit standalone provisioning only: this does not create a company in Admin.
        // Multi-company provisioning must supply ownership via the commercial workflow.
        if (!await db.ClinicOrganizations.AnyAsync(x => x.ClinicId == clinicId))
        {
            db.ClinicOrganizations.Add(new(clinicId, clinicId));
            await db.SaveChangesAsync();
        }
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var item in new[] { "Admin", "Reception", "Practitioner" })
            if (!await roles.RoleExistsAsync(item))
                Ensure(await roles.CreateAsync(new(item)));
        var user = new AppUser
        {
            UserName = name,
            ClinicId = clinicId,
            LockoutEnabled = true,
        };
        Ensure(await users.CreateAsync(user, password));
        Ensure(await users.AddToRoleAsync(user, role));
        await transaction.CommitAsync();
    }

    private static void Ensure(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(string.Join("; ", result.Errors.Select(x => x.Code)));
    }
}
