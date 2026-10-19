using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Exceptions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace GabineteFlow.Infrastructure;

public sealed class AuthenticationService(
    SignInManager<AppUser> signIn,
    UserManager<AppUser> users,
    ApplicationDbContext db,
    IConfiguration configuration,
    IHttpContextAccessor httpContextAccessor,
    ActiveStaffProfileResolver profiles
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
        if (
            tenantMode
                ? tenant is null || tenant.UserId != user.Id || tenant.EstablishmentId != context.ClinicId
                : user.ClinicId != context.ClinicId
        )
            throw new NotFoundException();
        var clinic = await db.Clinics.AsNoTracking().SingleAsync(c => c.Id == context.ClinicId, ct);
        var activeModules =
            tenantMode && tenant?.ActiveModules is not null
                ? tenant.ActiveModules.Where(code => GabineteFlow.Domain.Commercial.ModuleCatalog.IsLicensed(tenant.ActiveModules, code)).ToList()
                : GabineteFlow.Domain.Commercial.ModuleCatalog.All.Select(m => m.Code).ToList();

        var roles = tenantMode
            ? new List<string> { tenant!.UserRole }
            : (await users.GetRolesAsync(user)).ToList();
        var profile = await profiles.ResolveAsync(user.Id, context.ClinicId, tenant?.OrganizationId, ct);
        var capabilities = new List<string>();
        var admin = roles.Contains("Admin");
        var reception = roles.Contains("Reception");
        if (admin || reception)
            capabilities.AddRange([
                "Agenda.ReadTeam",
                "Appointments.Manage",
                "Patients.Manage",
                "Finance.Read",
                "Slots.Search",
            ]);
        if (admin)
            capabilities.AddRange(["Availability.Manage", "Clinical.Manage", "Communications.Manage"]);
        if (tenant?.OrganizationRole == "Leader")
            capabilities.Add("Team.Manage");
        var profileRequired = !admin && !reception && roles.Contains("Practitioner") && profile is null;
        if (!admin && !reception && profile is not null)
            capabilities.AddRange([
                "Agenda.ReadOwn",
                "Agenda.ReadBoard",
                "Appointments.Manage",
                "Availability.ReadOwn",
                "Slots.Search",
            ]);
        return new(
            user.Id,
            user.UserName,
            roles,
            clinic.Id,
            clinic.Name,
            clinic.TimeZone,
            activeModules,
            tenant?.OrganizationId,
            tenant?.OrganizationRole ?? "Member",
            profile?.StaffMemberId,
            profile?.PractitionerId,
            capabilities,
            profileRequired
        );
    }
}
