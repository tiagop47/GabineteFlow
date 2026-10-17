using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Exceptions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Http;

namespace GabineteFlow.Infrastructure;

public sealed class AuthenticationService(
    SignInManager<AppUser> signIn,
    UserManager<AppUser> users,
    ApplicationDbContext db,
    IConfiguration configuration,
    IHttpContextAccessor httpContextAccessor
) : IAuthenticationService
{
    public async Task<bool> LoginAsync(Guid clinicId, LoginRequest request)
    {
        if (
            string.IsNullOrWhiteSpace(request.Username)
            || request.Username.Length > 256
            || string.IsNullOrEmpty(request.Password)
            || request.Password.Length > 512
        )
            return false;
        var user = await users.FindByNameAsync(request.Username);
        if (user is null || (!configuration.GetValue<bool>("Tenancy:Enabled") && user.ClinicId != clinicId))
            return false;
        var result = await signIn.PasswordSignInAsync(user, request.Password, false, lockoutOnFailure: true);
        return result.Succeeded;
    }

    public Task LogoutAsync() => signIn.SignOutAsync();

    public async Task<SessionView> GetSessionAsync(ClinicContext context, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(context.ActorId) ?? throw new NotFoundException();
        var tenantMode = configuration.GetValue<bool>("Tenancy:Enabled");
        var tenant = httpContextAccessor.HttpContext?.Features.Get<TenantExecutionContext>();
        if (tenantMode
            ? tenant is null || tenant.UserId != user.Id || tenant.EstablishmentId != context.ClinicId
            : user.ClinicId != context.ClinicId)
            throw new NotFoundException();
        var clinic = await db.Clinics.AsNoTracking().SingleAsync(c => c.Id == context.ClinicId, ct);
        return new(
            user.Id,
            user.UserName,
            tenantMode ? new List<string> { tenant!.UserRole } : (await users.GetRolesAsync(user)).ToList(),
            clinic.Id,
            clinic.Name,
            clinic.TimeZone
        );
    }
}
