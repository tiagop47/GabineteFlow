using System.Net.Mail;
using System.Security.Claims;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Security;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Repositories;
using GabineteFlow.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Services;

public sealed partial class TeamMemberService
{
    public async Task<TeamMemberView> CreateAsync(CreateTeamMember request, CancellationToken ct)
    {
        var (name, email, role) = ValidateCreateRequest(request);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await using var admin = await AdminAsync(ct);
        await LockOrganizationAsync(admin, ct);
        if (
            request.EstablishmentId.HasValue
            && !await IsActiveOrganizationEstablishmentAsync(admin, request.EstablishmentId.Value, ct)
        )
        {
            throw new NotFoundException();
        }

        var user = await ResolveOrCreateUserAsync(admin, request, email, ct);
        if (
            await db.StaffMembers.AnyAsync(
                x => x.OrganizationId == Workspace.OrganizationId && x.UserId == user.Id,
                ct
            )
        )
        {
            throw new ConflictException("A conta já está associada a um colaborador desta organização.");
        }

        var member = new StaffMember(Workspace.OrganizationId, user.Id, name, request.TransferBufferMinutes);
        db.StaffMembers.Add(member);
        if (request.EstablishmentId is { } establishmentId)
        {
            await AssignInitialEstablishmentAsync(admin, member, establishmentId, role, ct);
        }

        Audit("Team.MemberCreated", member.Id);
        await db.SaveChangesAsync(ct);
        var view = await ViewAsync(admin, member, ct);
        await transaction.CommitAsync(ct);
        return view;
    }

    public async Task<TeamMemberView> UpdateAsync(Guid id, UpdateTeamMember request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await using var admin = await AdminAsync(ct);
        await LockOrganizationAsync(admin, ct);
        await StaffConcurrency.LockAsync(db, Workspace.OrganizationId, id, ct);
        var member =
            await db.StaffMembers.SingleOrDefaultAsync(
                x => x.Id == id && x.OrganizationId == Workspace.OrganizationId,
                ct
            ) ?? throw new NotFoundException();
        EnsureMemberWasNotRemoved(member);
        if (member.Version != request.Version)
        {
            throw new StaleVersionException();
        }

        if (!request.Active && await IsActiveOrganizationLeaderAsync(admin, member.UserId, ct))
        {
            throw new ConflictException(
                "A liderança tem de ser revogada na administração da plataforma antes de desativar este colaborador."
            );
        }

        await ValidateMemberBookingsForUpdateAsync(member, request, ct);
        var wasActive = member.Active;
        member.Change(request.Name, request.Active, request.TransferBufferMinutes);
        await SyncLinkedPractitionerNamesAsync(id, member.Name, ct);
        if (!request.Active)
        {
            await RevokeActiveAccessesAsync(admin, member.UserId, ct);
        }

        Audit(MemberUpdateAuditAction(wasActive, request.Active), id);
        await db.SaveChangesAsync(ct);
        var view = await ViewAsync(admin, member, ct);
        await transaction.CommitAsync(ct);
        return view;
    }

    /// <summary>
    ///     The leader chooses what an employee may see beyond their own agenda. Applies to the person in every
    ///     workspace of the organization and takes effect on their next request. Leaders always have full access.
    /// </summary>
    public async Task<TeamMemberView> SetPermissionsAsync(
        Guid id,
        SetTeamMemberPermissions request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await using var admin = await AdminAsync(ct);
        await LockOrganizationAsync(admin, ct);
        await StaffConcurrency.LockAsync(db, Workspace.OrganizationId, id, ct);
        var member =
            await db.StaffMembers.SingleOrDefaultAsync(
                x => x.Id == id && x.OrganizationId == Workspace.OrganizationId,
                ct
            ) ?? throw new NotFoundException();
        EnsureMemberWasNotRemoved(member);
        if (member.Version != request.Version)
        {
            throw new StaleVersionException();
        }

        if (await IsActiveOrganizationLeaderAsync(admin, member.UserId, ct))
        {
            throw new ConflictException("O líder da organização tem sempre acesso total.");
        }

        member.SetPermissions(request.Permissions);
        Audit("Team.PermissionsChanged", member.Id);
        await db.SaveChangesAsync(ct);
        var view = await ViewAsync(admin, member, ct);
        await transaction.CommitAsync(ct);
        return view;
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await using var admin = await AdminAsync(ct);
        await LockOrganizationAsync(admin, ct);
        await StaffConcurrency.LockAsync(db, Workspace.OrganizationId, id, ct);
        var member =
            await db.StaffMembers.SingleOrDefaultAsync(
                x => x.Id == id && x.OrganizationId == Workspace.OrganizationId,
                ct
            ) ?? throw new NotFoundException();

        if (
            member.UserId == Workspace.UserId
            || await IsActiveOrganizationLeaderAsync(admin, member.UserId, ct)
        )
        {
            throw new ConflictException("Não é possível remover o líder da organização.");
        }

        if (member.RemovedAtUtc.HasValue)
        {
            return;
        }

        var hasFutureBookings = await db.Appointments.AnyAsync(
            x =>
                x.StaffOrganizationId == Workspace.OrganizationId
                && x.StaffMemberId == id
                && x.EndsAt > clock.GetUtcNow()
                && (x.Status == AppointmentStatus.Scheduled || x.Status == AppointmentStatus.Confirmed),
            ct
        );
        if (hasFutureBookings)
        {
            throw new ConflictException(
                "Existem marcações futuras deste colaborador. Cancele ou transfira as marcações antes de remover o funcionário."
            );
        }

        member.Remove(clock.GetUtcNow());
        await RevokeActiveAccessesAsync(admin, member.UserId, ct);

        var linkedIds = await db
            .PractitionerStaffLinks.Where(x =>
                x.OrganizationId == Workspace.OrganizationId && x.StaffMemberId == id
            )
            .Select(x => x.PractitionerId)
            .ToListAsync(ct);
        var practitioners = await db.Practitioners.Where(x => linkedIds.Contains(x.Id)).ToListAsync(ct);
        foreach (var practitioner in practitioners)
        {
            practitioner.Deactivate();
        }

        var user = await users.FindByIdAsync(member.UserId);
        if (user is not null && !await IsOutsideInstallationAsync(user, ct))
        {
            await users.SetLockoutEnabledAsync(user, true);
            await users.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue);
            await users.UpdateSecurityStampAsync(user);
        }

        Audit("Team.MemberDeleted", id);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>
    ///     The leader gives a colleague a new temporary password (shown once). The colleague must replace it at the next
    ///     sign-in. Leaders, including the caller, are excluded: their access is restored by the platform administrator.
    /// </summary>
    public async Task<string> ResetPasswordAsync(Guid id, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await using var admin = await AdminAsync(ct);
        // Preserve global lock order: Subscriptions -> Staff.
        await LockOrganizationAsync(admin, ct);
        await StaffConcurrency.LockAsync(db, Workspace.OrganizationId, id, ct);
        var member =
            await db.StaffMembers.SingleOrDefaultAsync(
                x => x.Id == id && x.OrganizationId == Workspace.OrganizationId,
                ct
            ) ?? throw new NotFoundException();
        if (
            member.UserId == Workspace.UserId
            || await IsActiveOrganizationLeaderAsync(admin, member.UserId, ct)
        )
        {
            throw new ConflictException(
                "A password do líder não se repõe aqui. Altere a sua em «A minha conta» ou contacte o suporte da plataforma."
            );
        }

        if (!member.Active)
        {
            throw new ConflictException("O colaborador está inativo.");
        }

        var user = await users.FindByIdAsync(member.UserId) ?? throw new NotFoundException();
        if (await IsOutsideInstallationAsync(user, ct))
        {
            throw new ConflictException(
                "Esta conta não pertence à empresa desta instalação. Contacte o suporte da plataforma."
            );
        }

        var password = PasswordPolicy.GenerateTemporary();
        var reset = await users.ResetPasswordAsync(
            user,
            await users.GeneratePasswordResetTokenAsync(user),
            password
        );
        if (!reset.Succeeded)
        {
            throw new DomainException("Não foi possível repor a password.");
        }

        if (!(await users.GetClaimsAsync(user)).Any(x => x.Type == PasswordPolicy.MustChangeClaim))
        {
            await users.AddClaimAsync(user, new Claim(PasswordPolicy.MustChangeClaim, "1"));
        }

        await users.SetLockoutEndDateAsync(user, null);
        await users.ResetAccessFailedCountAsync(user);
        Audit("Team.PasswordReset", id);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return password;
    }

    internal static (string Name, string? Email, EstablishmentRole Role) ValidateCreateRequest(
        CreateTeamMember request
    )
    {
        var name = Rules.Text(request.Name, 100, "Colaborador");
        var email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim();
        if (
            email is not null
            && (
                email.Length > 254
                || !MailAddress.TryCreate(email, out var address)
                || address.Address != email
            )
        )
        {
            throw new DomainException("Indique um endereço de email válido.");
        }

        if (request.TransferBufferMinutes is < 0 or > 180)
        {
            throw new DomainException("A deslocação deve estar entre 0 e 180 minutos.");
        }

        var role = string.IsNullOrWhiteSpace(request.Role)
            ? EstablishmentRole.Practitioner
            : ParseRole(request.Role);
        if (!string.IsNullOrWhiteSpace(request.Role) && !request.EstablishmentId.HasValue)
        {
            throw new DomainException("Escolha o gabinete inicial para atribuir um papel.");
        }

        return (name, email, role);
    }

    private Task<AppUser> ResolveOrCreateUserAsync(
        AdminDbContext admin,
        CreateTeamMember request,
        string? email,
        CancellationToken ct
    )
    {
        return !string.IsNullOrWhiteSpace(request.ExistingUserId)
            ? ResolveExistingOrganizationUserAsync(admin, request, email, ct)
            : CreateNewUserAccountAsync(request, email, ct);
    }

    private async Task<AppUser> ResolveExistingOrganizationUserAsync(
        AdminDbContext admin,
        CreateTeamMember request,
        string? email,
        CancellationToken ct
    )
    {
        if (email is not null)
        {
            throw new DomainException("Não altere o email ao associar uma conta existente.");
        }

        if (!string.IsNullOrEmpty(request.Password))
        {
            throw new DomainException("Não indique password ao associar uma conta existente.");
        }

        var userId = request.ExistingUserId!;
        var authorized =
            await admin.EstablishmentAccesses.AnyAsync(
                x => x.OrganizationId == Workspace.OrganizationId && x.UserId == userId && x.Active,
                ct
            ) || await IsActiveOrganizationLeaderAsync(admin, userId, ct);
        if (!authorized)
        {
            throw new NotFoundException();
        }

        return await users.FindByIdAsync(userId) ?? throw new NotFoundException();
    }

    private async Task<AppUser> CreateNewUserAccountAsync(
        CreateTeamMember request,
        string? email,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
        {
            throw new DomainException("Indique o nome de acesso e uma password segura para a nova conta.");
        }

        if (email is not null)
        {
            var normalized = users.NormalizeEmail(email);
            await db.Database.AdvisoryLockAsync("RecoveryEmail:" + normalized, ct);
            if (await db.Users.AnyAsync(x => x.NormalizedEmail == normalized, ct))
            {
                throw new ConflictException("O email não está disponível para esta conta.");
            }
        }

        var user = new AppUser
        {
            ClinicId = Workspace.EstablishmentId,
            UserName = Rules.Text(request.Username, 100, "Nome de acesso"),
            Email = email,
            EmailConfirmed = false,
            LockoutEnabled = true,
        };
        var created = await users.CreateAsync(user, request.Password);
        if (!created.Succeeded)
        {
            throw new DomainException(
                "Não foi possível criar a conta. Verifique a disponibilidade do nome de acesso e a robustez da password."
            );
        }

        return user;
    }

    private async Task AssignInitialEstablishmentAsync(
        AdminDbContext admin,
        StaffMember member,
        Guid establishmentId,
        EstablishmentRole role,
        CancellationToken ct
    )
    {
        if (
            !await db.ClinicOrganizations.AnyAsync(
                x => x.ClinicId == establishmentId && x.OrganizationId == Workspace.OrganizationId,
                ct
            )
        )
        {
            throw new ConflictException("A associação operacional do gabinete à empresa não é válida.");
        }

        // Reception and Admin do not receive a clinical agenda profile automatically (MODELO-FUNCIONARIOS.md).
        if (role == EstablishmentRole.Practitioner)
        {
            var practitioner = new Practitioner(establishmentId, member.Name);
            db.Practitioners.Add(practitioner);
            db.PractitionerStaffLinks.Add(
                new PractitionerStaffLink(establishmentId, practitioner.Id, member.OrganizationId, member.Id)
            );
        }

        admin.EstablishmentAccesses.Add(
            new EstablishmentAccess(
                Guid.NewGuid(),
                member.OrganizationId,
                establishmentId,
                member.UserId,
                role,
                clock.GetUtcNow()
            )
        );
        await admin.SaveChangesAsync(ct);
    }

    internal static void EnsureMemberWasNotRemoved(StaffMember member)
    {
        if (member.RemovedAtUtc.HasValue)
        {
            throw new ConflictException(
                "Este colaborador foi removido e não pode ser alterado. A remoção mantém o histórico."
            );
        }
    }

    private async Task ValidateMemberBookingsForUpdateAsync(
        StaffMember member,
        UpdateTeamMember request,
        CancellationToken ct
    )
    {
        var transferChanged = member.TransferBufferMinutes != request.TransferBufferMinutes;
        if (request.Active && !transferChanged)
        {
            return;
        }

        var now = clock.GetUtcNow();
        var bookings = await db
            .Appointments.AsNoTracking()
            .Where(x =>
                x.StaffOrganizationId == Workspace.OrganizationId
                && x.StaffMemberId == member.Id
                && x.EndsAt > now
                && x.StartsAt > now.AddMinutes(-Rules.MaxDurationMinutes)
                && (x.Status == AppointmentStatus.Scheduled || x.Status == AppointmentStatus.Confirmed)
            )
            .OrderBy(x => x.StartsAt)
            .ToListAsync(ct);
        if (!request.Active && bookings.Count > 0)
        {
            throw new ConflictException(
                "Existem marcações futuras deste colaborador. Resolva-as antes de desativar; pode revogar os acessos de imediato."
            );
        }

        var blocking = bookings.Where(x => x.BlocksPractitioner && !x.PendingApproval).ToArray();
        for (var index = 1; index < blocking.Length; index++)
        {
            if (
                blocking[index - 1].ClinicId != blocking[index].ClinicId
                && blocking[index - 1].EndsAt.AddMinutes(request.TransferBufferMinutes)
                    > blocking[index].StartsAt
            )
            {
                throw new ConflictException("O tempo de deslocação colide com marcações existentes.");
            }
        }
    }

    private async Task SyncLinkedPractitionerNamesAsync(Guid memberId, string name, CancellationToken ct)
    {
        var linkedIds = await db
            .PractitionerStaffLinks.Where(x =>
                x.OrganizationId == Workspace.OrganizationId && x.StaffMemberId == memberId
            )
            .Select(x => x.PractitionerId)
            .ToListAsync(ct);
        foreach (
            var practitioner in await db.Practitioners.Where(x => linkedIds.Contains(x.Id)).ToListAsync(ct)
        )
        {
            if (practitioner.Name != name)
            {
                practitioner.Update(name, practitioner.TypeId);
            }
        }
    }

    private async Task RevokeActiveAccessesAsync(AdminDbContext admin, string userId, CancellationToken ct)
    {
        var accesses = await admin
            .EstablishmentAccesses.Where(x =>
                x.OrganizationId == Workspace.OrganizationId && x.UserId == userId && x.Active
            )
            .ToListAsync(ct);
        foreach (var access in accesses)
        {
            access.Revoke();
            Audit("Team.AssignmentRevoked", access.Id);
        }

        await admin.SaveChangesAsync(ct);
    }

    private static string MemberUpdateAuditAction(bool wasActive, bool active)
    {
        return wasActive == active ? "Team.MemberUpdated"
            : active ? "Team.MemberReactivated"
            : "Team.MemberDeactivated";
    }
}
