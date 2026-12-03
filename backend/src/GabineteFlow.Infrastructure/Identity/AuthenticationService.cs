using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Security;
using GabineteFlow.Domain.Entities;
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
    IEstablishmentDirectory directory,
    IHttpContextAccessor httpContextAccessor,
    ActiveStaffProfileResolver profiles,
    IInstallationSupportContact support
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
        if (
            user is null
            || await users.IsInRoleAsync(user, IPatientPortalIdentity.Role)
            || (await directory.ListAsync(user.Id, CancellationToken.None)).Count == 0
        )
            return false;
        var result = await signIn.PasswordSignInAsync(user, request.Password, false, lockoutOnFailure: true);
        return result.Succeeded;
    }

    public Task LogoutAsync() => signIn.SignOutAsync();

    public async Task<bool> ChangePasswordAsync(string userId, ChangePasswordRequest request)
    {
        if (
            string.IsNullOrEmpty(request.CurrentPassword)
            || string.IsNullOrEmpty(request.NewPassword)
            || request.CurrentPassword.Length > 512
            || request.NewPassword.Length > 512
            || request.NewPassword == request.CurrentPassword
        )
            return false;
        var user = await users.FindByIdAsync(userId);
        if (user is null)
            return false;
        // A wrong current password counts towards the lockout like a failed login.
        if (!await users.CheckPasswordAsync(user, request.CurrentPassword))
        {
            await users.AccessFailedAsync(user);
            return false;
        }
        if (!(await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword)).Succeeded)
            return false;
        var claims = await users.GetClaimsAsync(user);
        foreach (var claim in claims.Where(x => x.Type == PasswordPolicy.MustChangeClaim))
            await users.RemoveClaimAsync(user, claim);
        await users.ResetAccessFailedCountAsync(user);
        // ChangePasswordAsync rotated the security stamp: keep this session, drop the others.
        await signIn.RefreshSignInAsync(user);
        return true;
    }

    public async Task<SessionView> GetSessionAsync(ClinicContext context, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(context.ActorId) ?? throw new NotFoundException();
        var tenant = httpContextAccessor.HttpContext?.Features.Get<EstablishmentExecutionContext>();
        if (tenant is null || tenant.UserId != user.Id || tenant.EstablishmentId != context.ClinicId)
            throw new NotFoundException();
        var clinic = await db.Clinics.AsNoTracking().SingleAsync(c => c.Id == context.ClinicId, ct);
        var activeModules = tenant
            .ActiveModules.Where(code =>
                GabineteFlow.Domain.Commercial.ModuleCatalog.IsLicensed(tenant.ActiveModules, code)
            )
            .ToList();
        var roles = new List<string> { tenant.UserRole };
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
        {
            capabilities.AddRange([
                "Agenda.ReadOwn",
                "Appointments.Manage",
                "Availability.ReadOwn",
                "Slots.Search",
            ]);
            // Granted per person by the leader; by default an employee only sees their own agenda.
            if (profile.Has(StaffPermissions.TeamAgenda))
                capabilities.Add("Agenda.ReadBoard");
            else if (profile.Has(StaffPermissions.TeamAgendaBilled))
                capabilities.AddRange(["Agenda.ReadBoard", "Agenda.ReadBoardBilledOnly"]);
        }
        var staffMemberId =
            profile?.StaffMemberId
            ?? (
                tenant?.OrganizationId is { } orgId
                    ? await db
                        .StaffMembers.AsNoTracking()
                        .Where(x => x.OrganizationId == orgId && x.UserId == user.Id && x.Active)
                        .Select(x => (Guid?)x.Id)
                        .SingleOrDefaultAsync(ct)
                    : null
            );
        var hasSigningPin =
            staffMemberId.HasValue
            && tenant?.OrganizationId is { } pinOrgId
            && await db
                .StaffPinCredentials.AsNoTracking()
                .AnyAsync(x => x.OrganizationId == pinOrgId && x.StaffMemberId == staffMemberId.Value, ct);
        // Platform support is for whoever manages: the company leader and gabinete managers (Admin).
        // Reception and employees do not receive the field at all.
        var supportContact =
            (tenant?.OrganizationRole == "Leader" || admin) && tenant?.OrganizationId is { } supportOrgId
                ? await support.GetAsync(supportOrgId, ct)
                : null;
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
            staffMemberId,
            profile?.PractitionerId,
            capabilities,
            profileRequired,
            (await users.GetClaimsAsync(user)).Any(x => x.Type == PasswordPolicy.MustChangeClaim),
            hasSigningPin,
            supportContact
        );
    }
}
