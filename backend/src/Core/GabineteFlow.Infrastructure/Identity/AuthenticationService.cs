using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Security;
using GabineteFlow.Domain.Commercial;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Persistence.Postgres;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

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
        {
            return false;
        }

        var normalized = users.NormalizeName(request.Username);
        await using var transaction = await db.Database.BeginTransactionAsync();
        // Serialize concurrent login and password-change attempts on the same account so AccessFailedCount
        // and LockoutEnd cannot race across parallel requests or multiple API instances.
        var user = await db
            .Users.Where(x => x.NormalizedUserName == normalized)
            .ForUpdate()
            .SingleOrDefaultAsync();
        if (
            user is null
            || await users.IsInRoleAsync(user, IPatientPortalIdentity.Role)
            || (await directory.ListAsync(user.Id, CancellationToken.None)).Count == 0
        )
        {
            return false;
        }

        var result = await signIn.PasswordSignInAsync(user, request.Password, false, true);
        await transaction.CommitAsync();
        return result.Succeeded;
    }

    public async Task LogoutAsync()
    {
        var principal = httpContextAccessor.HttpContext?.User;
        if (principal?.Identity?.IsAuthenticated == true)
        {
            var user = await users.GetUserAsync(principal);
            if (user is not null)
            {
                await users.UpdateSecurityStampAsync(user);
            }
        }

        await signIn.SignOutAsync();
    }

    public async Task<bool> ChangePasswordAsync(string userId, ChangePasswordRequest request)
    {
        if (
            string.IsNullOrEmpty(request.CurrentPassword)
            || string.IsNullOrEmpty(request.NewPassword)
            || request.CurrentPassword.Length > 512
            || request.NewPassword.Length > 512
            || request.NewPassword == request.CurrentPassword
        )
        {
            return false;
        }

        AppUser? user;
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            user = await db.Users.Where(x => x.Id == userId).ForUpdate().SingleOrDefaultAsync();
            if (user is null)
            {
                return false;
            }

            // A wrong current password counts towards the lockout like a failed login.
            if (!await users.CheckPasswordAsync(user, request.CurrentPassword))
            {
                await users.AccessFailedAsync(user);
                await transaction.CommitAsync();
                return false;
            }

            if (
                !(
                    await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword)
                ).Succeeded
            )
            {
                return false;
            }

            var claims = await users.GetClaimsAsync(user);
            foreach (var claim in claims.Where(x => x.Type == PasswordPolicy.MustChangeClaim))
            {
                await users.RemoveClaimAsync(user, claim);
            }

            await users.ResetAccessFailedCountAsync(user);
            await transaction.CommitAsync();
        }

        // ChangePasswordAsync rotated the security stamp: keep this session, drop the others.
        await signIn.RefreshSignInAsync(user);
        return true;
    }

    public async Task<SessionView> GetSessionAsync(ClinicContext context, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(context.ActorId) ?? throw new NotFoundException();
        var tenant = RequireTenantOf(user, context);
        var clinic = await db.Clinics.AsNoTracking().SingleAsync(c => c.Id == context.ClinicId, ct);
        var activeModules = tenant
            .ActiveModules.Where(code => ModuleCatalog.IsLicensed(tenant.ActiveModules, code))
            .ToList();
        var profile = await profiles.ResolveAsync(user.Id, context.ClinicId, tenant.OrganizationId, ct);
        var staffMemberId = profile?.StaffMemberId ?? await FindActiveStaffMemberIdAsync(tenant, ct);
        var hasSigningPin = await ReadSigningPinStatusAsync(tenant, staffMemberId, ct);
        var supportContact = await ReadSupportContactAsync(tenant, ct);
        return new SessionView(
            user.Id,
            user.UserName,
            [tenant.UserRole],
            clinic.Id,
            clinic.Name,
            clinic.TimeZone,
            activeModules,
            tenant.OrganizationId,
            tenant.OrganizationRole,
            staffMemberId,
            profile?.PractitionerId,
            SessionCapabilities(tenant, profile),
            tenant.UserRole == "Practitioner" && profile is null,
            (await users.GetClaimsAsync(user)).Any(x => x.Type == PasswordPolicy.MustChangeClaim),
            hasSigningPin,
            supportContact
        );
    }

    // The tenant resolved for this request must belong to the same user and gabinete; otherwise the session is denied.
    private EstablishmentExecutionContext RequireTenantOf(AppUser user, ClinicContext context)
    {
        var tenant = httpContextAccessor.HttpContext?.Features.Get<EstablishmentExecutionContext>();
        if (tenant is null || tenant.UserId != user.Id || tenant.EstablishmentId != context.ClinicId)
        {
            throw new NotFoundException();
        }

        return tenant;
    }

    // Platform support is for whoever manages: the company leader and gabinete managers (Admin).
    // Reception and employees do not receive the field at all.
    private async Task<SupportContactView?> ReadSupportContactAsync(
        EstablishmentExecutionContext tenant,
        CancellationToken ct
    )
    {
        return tenant.OrganizationRole == "Leader" || tenant.UserRole == "Admin"
            ? await support.GetAsync(tenant.OrganizationId, ct)
            : null;
    }

    private Task<Guid?> FindActiveStaffMemberIdAsync(
        EstablishmentExecutionContext tenant,
        CancellationToken ct
    )
    {
        return db
            .StaffMembers.AsNoTracking()
            .Where(x => x.OrganizationId == tenant.OrganizationId && x.UserId == tenant.UserId && x.Active)
            .Select(x => (Guid?)x.Id)
            .SingleOrDefaultAsync(ct);
    }

    private async Task<bool?> ReadSigningPinStatusAsync(
        EstablishmentExecutionContext tenant,
        Guid? staffMemberId,
        CancellationToken ct
    )
    {
        if (tenant.UserRole is not ("Admin" or "Reception") && tenant.OrganizationRole != "Leader")
        {
            return null;
        }

        return staffMemberId.HasValue
            && await db
                .StaffPinCredentials.AsNoTracking()
                .AnyAsync(
                    x => x.OrganizationId == tenant.OrganizationId && x.StaffMemberId == staffMemberId.Value,
                    ct
                );
    }

    private static IReadOnlyList<string> SessionCapabilities(
        EstablishmentExecutionContext tenant,
        ActiveStaffProfile? profile
    )
    {
        var capabilities = new List<string>();
        var admin = tenant.UserRole == "Admin";
        var reception = tenant.UserRole == "Reception";
        if (admin || reception)
        {
            capabilities.AddRange([
                "Agenda.ReadTeam",
                "Appointments.Manage",
                "Patients.Manage",
                "Finance.Read",
                "Slots.Search",
            ]);
        }

        if (admin)
        {
            capabilities.AddRange(["Availability.Manage", "Clinical.Manage", "Communications.Manage"]);
        }

        if (tenant.OrganizationRole == "Leader")
        {
            capabilities.Add("Team.Manage");
        }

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
            {
                capabilities.Add("Agenda.ReadBoard");
            }
            else if (profile.Has(StaffPermissions.TeamAgendaBilled))
            {
                capabilities.AddRange(["Agenda.ReadBoard", "Agenda.ReadBoardBilledOnly"]);
            }
        }

        return capabilities;
    }
}
