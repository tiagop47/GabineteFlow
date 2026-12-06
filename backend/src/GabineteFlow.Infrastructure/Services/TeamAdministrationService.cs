using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace GabineteFlow.Infrastructure.Services;

// Team changes span operational identity and administrative memberships. Both contexts use
// the SAME connection/transaction; an identity is never committed without its staff record.
public sealed partial class TeamAdministrationService(
    ApplicationDbContext db,
    UserManager<AppUser> users,
    IHttpContextAccessor http,
    TimeProvider clock
) : ITeamAdministrationService
{
    private EstablishmentExecutionContext Workspace =>
        http.HttpContext?.Features.Get<EstablishmentExecutionContext>()
            is { OrganizationRole: "Leader" } tenant
            ? tenant
            : throw new UnauthorizedAccessException("Só o líder da organização pode gerir a equipa.");

    private async Task<AdminDbContext> AdminAsync(CancellationToken ct)
    {
        var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(db.Database.GetDbConnection()).Options
        );
        try
        {
            if (db.Database.CurrentTransaction is { } transaction)
                await admin.Database.UseTransactionAsync(transaction.GetDbTransaction(), ct);
            var tenant = Workspace;
            if (
                !await admin.OrganizationLeaders.AnyAsync(
                    x => x.OrganizationId == tenant.OrganizationId && x.UserId == tenant.UserId && x.Active,
                    ct
                )
                || !await admin.Organizations.AnyAsync(
                    x => x.Id == tenant.OrganizationId && x.Status == OrganizationStatus.Active,
                    ct
                )
            )
                throw new UnauthorizedAccessException("A liderança da organização já não está ativa.");
            return admin;
        }
        catch
        {
            await admin.DisposeAsync();
            throw;
        }
    }

    private async Task<Subscription> LockOrganizationAsync(AdminDbContext admin, CancellationToken ct)
    {
        var organizationId = Workspace.OrganizationId;
        var sub =
            await admin
                .Subscriptions.Where(x => x.OrganizationId == organizationId)
                .ForUpdate()
                .SingleOrDefaultAsync(ct)
            ?? throw new UnauthorizedAccessException("A organização não tem subscrição.");
        if (!sub.IsOperational(clock.GetUtcNow()))
            throw new UnauthorizedAccessException("A subscrição não permite esta operação.");
        return sub;
    }

    private Task<bool> IsActiveOrganizationEstablishmentAsync(
        AdminDbContext admin,
        Guid establishmentId,
        CancellationToken ct
    ) =>
        admin.Establishments.AnyAsync(
            x => x.Id == establishmentId && x.OrganizationId == Workspace.OrganizationId && x.Active,
            ct
        );

    private Task<bool> IsActiveOrganizationLeaderAsync(
        AdminDbContext admin,
        string userId,
        CancellationToken ct
    ) =>
        admin.OrganizationLeaders.AnyAsync(
            x => x.OrganizationId == Workspace.OrganizationId && x.UserId == userId && x.Active,
            ct
        );

    public async Task<PagedResult<TeamMemberView>> ListAsync(
        string? query,
        int page,
        int pageSize,
        CancellationToken ct,
        bool? active = null
    )
    {
        if (query?.Length > 100 || page is < 1 or > 10000 || pageSize is < 1 or > 100)
            throw new DomainException("Pesquisa ou paginação inválida.");
        await using var admin = await AdminAsync(ct);
        var org = Workspace.OrganizationId;
        var term = query?.Trim() ?? "";
        var filtered = db
            .StaffMembers.AsNoTracking()
            .Where(x =>
                x.OrganizationId == org
                && (active == null || x.Active == active.Value)
                && (term == "" || EF.Functions.ILike(x.Name, $"%{term}%"))
            );
        var count = await filtered.CountAsync(ct);
        page = Math.Min(page, Math.Max(1, (int)Math.Ceiling(count / (double)pageSize)));
        var rows = await filtered
            .OrderBy(x => x.Name)
            .ThenBy(x => x.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);
        var staffIds = rows.Select(x => x.Id).ToArray();
        var userIds = rows.Select(x => x.UserId).ToArray();
        var accesses = await (
            from access in admin.EstablishmentAccesses.AsNoTracking()
            join est in admin.Establishments
                on new { access.OrganizationId, Id = access.EstablishmentId } equals new
                {
                    est.OrganizationId,
                    est.Id,
                }
            where access.OrganizationId == org && userIds.Contains(access.UserId)
            orderby est.Name
            select new
            {
                access.UserId,
                access.EstablishmentId,
                est.Name,
                access.Role,
                access.Active,
                EstablishmentActive = est.Active,
                access.Version,
            }
        ).ToListAsync(ct);
        var links = await db
            .PractitionerStaffLinks.AsNoTracking()
            .Where(x => x.OrganizationId == org && staffIds.Contains(x.StaffMemberId))
            .ToListAsync(ct);
        var names = await db.Users.Where(x => userIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var leaders = (
            await admin
                .OrganizationLeaders.AsNoTracking()
                .Where(x => x.OrganizationId == org && x.Active)
                .Select(x => x.UserId)
                .ToListAsync(ct)
        ).ToHashSet();
        // Same eligibility as the signing PIN endpoints: Admin/Reception in an active establishment.
        var pinEligible = accesses
            .Where(x =>
                x.Active
                && x.EstablishmentActive
                && x.Role is EstablishmentRole.Admin or EstablishmentRole.Reception
            )
            .Select(x => x.UserId)
            .ToHashSet();
        var result = rows.Select(member =>
            {
                var assignments = accesses
                    .Where(x => x.UserId == member.UserId)
                    .Select(x => new TeamAssignmentView(
                        x.EstablishmentId,
                        x.Name,
                        x.Role.ToString(),
                        x.Active,
                        links
                            .FirstOrDefault(l =>
                                l.StaffMemberId == member.Id && l.ClinicId == x.EstablishmentId
                            )
                            ?.PractitionerId,
                        x.Version
                    ))
                    .ToArray();
                return new TeamMemberView(
                    member.Id,
                    member.UserId,
                    member.Name,
                    names[member.UserId].UserName,
                    member.Active,
                    member.TransferBufferMinutes,
                    member.Version,
                    assignments,
                    member.Active && (leaders.Contains(member.UserId) || pinEligible.Contains(member.UserId)),
                    names[member.UserId].Email,
                    names[member.UserId].EmailConfirmed,
                    member.Permissions
                );
            })
            .ToArray();
        return new(result, page, pageSize, count);
    }

    private async Task<TeamMemberView> ViewAsync(
        AdminDbContext admin,
        StaffMember staff,
        CancellationToken ct
    )
    {
        var accesses = await (
            from access in admin.EstablishmentAccesses.AsNoTracking()
            join est in admin.Establishments
                on new { access.OrganizationId, Id = access.EstablishmentId } equals new
                {
                    est.OrganizationId,
                    est.Id,
                }
            where access.OrganizationId == staff.OrganizationId && access.UserId == staff.UserId
            orderby est.Name
            select new
            {
                access.EstablishmentId,
                est.Name,
                access.Role,
                access.Active,
                EstablishmentActive = est.Active,
                access.Version,
            }
        ).ToListAsync(ct);
        var links = await db
            .PractitionerStaffLinks.AsNoTracking()
            .Where(x => x.OrganizationId == staff.OrganizationId && x.StaffMemberId == staff.Id)
            .ToListAsync(ct);
        var user = await db.Users.SingleAsync(x => x.Id == staff.UserId, ct);
        var isLeader = await admin.OrganizationLeaders.AnyAsync(
            x => x.OrganizationId == staff.OrganizationId && x.UserId == staff.UserId && x.Active,
            ct
        );
        // Same eligibility as the signing PIN endpoints: Admin/Reception in an active establishment.
        var canHoldPin =
            staff.Active
            && (
                isLeader
                || accesses.Any(x =>
                    x.Active
                    && x.EstablishmentActive
                    && x.Role is EstablishmentRole.Admin or EstablishmentRole.Reception
                )
            );
        return new(
            staff.Id,
            staff.UserId,
            staff.Name,
            user.UserName,
            staff.Active,
            staff.TransferBufferMinutes,
            staff.Version,
            accesses
                .Select(x => new TeamAssignmentView(
                    x.EstablishmentId,
                    x.Name,
                    x.Role.ToString(),
                    x.Active,
                    links.FirstOrDefault(l => l.ClinicId == x.EstablishmentId)?.PractitionerId,
                    x.Version
                ))
                .ToArray(),
            canHoldPin,
            user.Email,
            user.EmailConfirmed,
            staff.Permissions
        );
    }

    public async Task<TeamMemberView> EnsureLeaderMemberAsync(CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await using var admin = await AdminAsync(ct);
        await LockOrganizationAsync(admin, ct);
        var member = await db.StaffMembers.SingleOrDefaultAsync(
            x => x.OrganizationId == Workspace.OrganizationId && x.UserId == Workspace.UserId,
            ct
        );
        if (member is null)
        {
            var user = await users.FindByIdAsync(Workspace.UserId) ?? throw new NotFoundException();
            member = new StaffMember(
                Workspace.OrganizationId,
                user.Id,
                Rules.Text(user.UserName, 100, "Nome do líder")
            );
            db.StaffMembers.Add(member);
            Audit("Team.LeaderMemberCreated", member.Id);
            await db.SaveChangesAsync(ct);
        }

        var view = await ViewAsync(admin, member, ct);
        await transaction.CommitAsync(ct);
        return view;
    }

    private async Task<bool> IsOutsideInstallationAsync(AppUser user, CancellationToken ct)
    {
        return !await db.ClinicOrganizations.AnyAsync(
            x => x.ClinicId == user.ClinicId && x.OrganizationId == Workspace.OrganizationId,
            ct
        );
    }

    /// <summary>Agenda profiles of one workspace with their owner in the team and how much history they hold,
    /// so the leader can give an old profile (with its appointments) to the right person.</summary>
    public async Task<IReadOnlyList<AgendaProfileView>> ListAgendaProfilesAsync(
        Guid establishmentId,
        CancellationToken ct
    )
    {
        var organization = Workspace.OrganizationId;
        if (
            !await db.ClinicOrganizations.AnyAsync(
                x => x.ClinicId == establishmentId && x.OrganizationId == organization,
                ct
            )
        )
            throw new NotFoundException();
        var now = clock.GetUtcNow();
        return await db
            .Practitioners.AsNoTracking()
            .Where(p => p.ClinicId == establishmentId)
            .Select(p => new
            {
                p.Id,
                p.Name,
                p.Active,
                Owner = db
                    .PractitionerStaffLinks.Where(l =>
                        l.ClinicId == establishmentId && l.PractitionerId == p.Id
                    )
                    .Join(
                        db.StaffMembers,
                        l => new { l.OrganizationId, Id = l.StaffMemberId },
                        s => new { s.OrganizationId, s.Id },
                        (l, s) => new { s.Id, s.Name }
                    )
                    .FirstOrDefault(),
                Appointments = db.Appointments.Count(a =>
                    a.ClinicId == establishmentId && a.PractitionerId == p.Id
                ),
                Upcoming = db.Appointments.Count(a =>
                    a.ClinicId == establishmentId
                    && a.PractitionerId == p.Id
                    && a.StartsAt >= now
                    && (a.Status == AppointmentStatus.Scheduled || a.Status == AppointmentStatus.Confirmed)
                ),
            })
            .OrderBy(x => x.Owner != null)
            .ThenBy(x => x.Name)
            .ThenBy(x => x.Id)
            .Select(x => new AgendaProfileView(
                x.Id,
                x.Name,
                x.Active,
                x.Owner == null ? null : x.Owner.Id,
                x.Owner == null ? null : x.Owner.Name,
                x.Appointments,
                x.Upcoming
            ))
            .ToListAsync(ct);
    }

    private void Audit(string action, Guid id) =>
        db.AuditEntries.Add(new(Workspace.EstablishmentId, Workspace.UserId, action, id, clock.GetUtcNow()));
}
