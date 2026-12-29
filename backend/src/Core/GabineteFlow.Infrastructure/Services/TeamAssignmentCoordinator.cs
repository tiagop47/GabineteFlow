using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Services;

/// <summary>
///     Coordinates establishment assignments, revocations, agenda profile linking/replacement,
///     and future-booking staff updates for team members (SRP).
/// </summary>
internal sealed class TeamAssignmentCoordinator(
    ApplicationDbContext db,
    TeamAdminScope scope,
    TimeProvider clock,
    Action<string, Guid> audit,
    Func<AdminDbContext, StaffMember, CancellationToken, Task<TeamMemberView>> buildView
)
{
    private EstablishmentExecutionContext Workspace => scope.Workspace;

    public async Task<TeamMemberView> AssignAsync(
        Guid id,
        Guid establishmentId,
        AssignTeamMember request,
        CancellationToken ct
    )
    {
        var role = ParseAndValidateAssignRole(request);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await using var admin = await scope.AdminAsync(ct);
        await scope.LockOrganizationAsync(admin, ct);
        var member =
            await db.StaffMembers.SingleOrDefaultAsync(
                x => x.Id == id && x.OrganizationId == Workspace.OrganizationId,
                ct
            ) ?? throw new NotFoundException();
        if (
            !await admin.Establishments.AnyAsync(
                x => x.Id == establishmentId && x.OrganizationId == Workspace.OrganizationId && x.Active,
                ct
            )
        )
        {
            throw new NotFoundException();
        }

        await EnsureClinicOwnershipAsync(establishmentId, ct);
        TeamMemberService.EnsureMemberWasNotRemoved(member);
        if (!member.Active)
        {
            throw new NotFoundException();
        }

        var access = await admin.EstablishmentAccesses.SingleOrDefaultAsync(
            x =>
                x.EstablishmentId == establishmentId
                && x.UserId == member.UserId
                && x.OrganizationId == Workspace.OrganizationId,
            ct
        );
        if ((access?.Version ?? 0) != request.Version)
        {
            throw new StaleVersionException();
        }

        if (role == EstablishmentRole.Practitioner || request.PractitionerId.HasValue)
        {
            await AssignAgendaProfileAsync(member, establishmentId, request, ct);
        }

        access = UpsertEstablishmentAccess(admin, access, member, establishmentId, role);
        await admin.SaveChangesAsync(ct);
        audit("Team.AssignmentUpdated", access.Id);
        await db.SaveChangesAsync(ct);
        var view = await buildView(admin, member, ct);
        await transaction.CommitAsync(ct);
        return view;
    }

    public async Task RevokeAsync(Guid id, Guid establishmentId, int version, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await using var admin = await scope.AdminAsync(ct);
        await scope.LockOrganizationAsync(admin, ct);
        var member =
            await db.StaffMembers.SingleOrDefaultAsync(
                x => x.Id == id && x.OrganizationId == Workspace.OrganizationId,
                ct
            ) ?? throw new NotFoundException();
        var access =
            await admin.EstablishmentAccesses.SingleOrDefaultAsync(
                x =>
                    x.OrganizationId == member.OrganizationId
                    && x.EstablishmentId == establishmentId
                    && x.UserId == member.UserId,
                ct
            ) ?? throw new NotFoundException();
        TeamMemberService.EnsureMemberWasNotRemoved(member);
        if (access.Version != version)
        {
            throw new StaleVersionException();
        }

        access.Revoke();
        await admin.SaveChangesAsync(ct);
        audit("Team.AssignmentRevoked", access.Id);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    internal static EstablishmentRole ParseRole(string? role)
    {
        if (
            string.IsNullOrWhiteSpace(role)
            || int.TryParse(role, out _)
            || !Enum.TryParse<EstablishmentRole>(role, out var parsed)
            || !Enum.IsDefined(parsed)
        )
        {
            throw new DomainException("Papel inválido.");
        }

        return parsed;
    }

    private static EstablishmentRole ParseAndValidateAssignRole(AssignTeamMember request)
    {
        var role = ParseRole(request.Role);
        if (
            request.CreateNewProfile
            && (role != EstablishmentRole.Practitioner || request.PractitionerId.HasValue)
        )
        {
            throw new DomainException(
                "Para criar um perfil novo, escolha o papel Funcionário e deixe o perfil existente por selecionar."
            );
        }

        return role;
    }

    private async Task EnsureClinicOwnershipAsync(Guid establishmentId, CancellationToken ct)
    {
        var ownership = await db.ClinicOrganizations.SingleOrDefaultAsync(
            x => x.ClinicId == establishmentId,
            ct
        );
        if (ownership is not null && ownership.OrganizationId != Workspace.OrganizationId)
        {
            throw new ConflictException("O gabinete já pertence a outra organização operacional.");
        }

        if (ownership is null)
        {
            db.ClinicOrganizations.Add(new ClinicOrganization(establishmentId, Workspace.OrganizationId));
        }
    }

    private async Task AssignAgendaProfileAsync(
        StaffMember member,
        Guid establishmentId,
        AssignTeamMember request,
        CancellationToken ct
    )
    {
        var prior = await db.PractitionerStaffLinks.SingleOrDefaultAsync(
            x =>
                x.ClinicId == establishmentId
                && x.OrganizationId == member.OrganizationId
                && x.StaffMemberId == member.Id,
            ct
        );
        var practitioner = await ResolveOrCreatePractitionerAsync(
            establishmentId,
            member,
            prior,
            request,
            ct
        );
        await LockAgendaProfilesAsync(establishmentId, prior?.PractitionerId, practitioner.Id, ct);

        var old = await db.PractitionerStaffLinks.SingleOrDefaultAsync(
            x => x.ClinicId == establishmentId && x.PractitionerId == practitioner.Id,
            ct
        );
        if (old is not null && old.StaffMemberId != member.Id)
        {
            throw new ConflictException("O profissional já está associado a outro colaborador.");
        }

        if (prior is not null && prior.PractitionerId != practitioner.Id)
        {
            await ReplaceUnusedAgendaProfileAsync(establishmentId, prior.PractitionerId, ct);
        }

        await StaffConcurrency.LockAsync(db, member.OrganizationId, member.Id, ct);
        if (old is null)
        {
            db.PractitionerStaffLinks.Add(
                new PractitionerStaffLink(establishmentId, practitioner.Id, member.OrganizationId, member.Id)
            );
        }

        if (practitioner.Name != member.Name)
        {
            practitioner.Update(member.Name, practitioner.TypeId);
        }

        await AssignFutureBookingsToStaffAsync(establishmentId, practitioner.Id, member, ct);
    }

    private async Task<Practitioner> ResolveOrCreatePractitionerAsync(
        Guid establishmentId,
        StaffMember member,
        PractitionerStaffLink? prior,
        AssignTeamMember request,
        CancellationToken ct
    )
    {
        var profileId = request.CreateNewProfile ? null : request.PractitionerId ?? prior?.PractitionerId;
        if (profileId.HasValue)
        {
            return await db.Practitioners.SingleOrDefaultAsync(
                    x => x.ClinicId == establishmentId && x.Id == profileId && x.Active,
                    ct
                ) ?? throw new NotFoundException();
        }

        var practitioner = new Practitioner(establishmentId, member.Name);
        db.Practitioners.Add(practitioner);
        return practitioner;
    }

    private async Task LockAgendaProfilesAsync(
        Guid establishmentId,
        Guid? priorPractitionerId,
        Guid practitionerId,
        CancellationToken ct
    )
    {
        if (priorPractitionerId is { } priorId && priorId != practitionerId)
        {
            // Lock both the outgoing and incoming agenda profiles in deterministic GUID order before
            // checking ProfileUsedAsync so concurrent bookings/schedules on prior cannot slip in.
            var (firstId, secondId) =
                priorId.CompareTo(practitionerId) <= 0
                    ? (priorId, practitionerId)
                    : (practitionerId, priorId);
            await AvailabilityRepository.LockAsync(db, establishmentId, firstId, ct);
            await AvailabilityRepository.LockAsync(db, establishmentId, secondId, ct);
            return;
        }

        await AvailabilityRepository.LockAsync(db, establishmentId, practitionerId, ct);
    }

    private async Task ReplaceUnusedAgendaProfileAsync(
        Guid establishmentId,
        Guid priorPractitionerId,
        CancellationToken ct
    )
    {
        // Swapping the agenda profile is allowed only while the current one was never used: no
        // appointment, clinical record or schedule refers to it, so the link carries no history.
        if (await ProfileUsedAsync(establishmentId, priorPractitionerId, ct))
        {
            throw new ConflictException(
                "O colaborador já tem um perfil de agenda com histórico neste gabinete. Use esse perfil."
            );
        }

        // Links are protected from deletion in SaveChanges (traceability); this one has nothing to trace.
        await db
            .PractitionerStaffLinks.Where(x =>
                x.ClinicId == establishmentId && x.PractitionerId == priorPractitionerId
            )
            .ExecuteDeleteAsync(ct);
        (
            await db.Practitioners.SingleAsync(
                x => x.ClinicId == establishmentId && x.Id == priorPractitionerId,
                ct
            )
        ).Deactivate();
        audit("Team.AgendaProfileReplaced", priorPractitionerId);
    }

    private async Task AssignFutureBookingsToStaffAsync(
        Guid establishmentId,
        Guid practitionerId,
        StaffMember member,
        CancellationToken ct
    )
    {
        var now = clock.GetUtcNow();
        var future = await db
            .Appointments.Where(x =>
                x.ClinicId == establishmentId
                && x.PractitionerId == practitionerId
                && x.EndsAt > now
                && x.StartsAt > now.AddMinutes(-Rules.MaxDurationMinutes)
                && (x.Status == AppointmentStatus.Scheduled || x.Status == AppointmentStatus.Confirmed)
            )
            .ToListAsync(ct);
        foreach (var booking in future)
        {
            booking.AssignStaff(member.OrganizationId, member.Id);
        }

        await StaffConcurrency.EnsureAvailableBatchAsync(db, future, member, ct);
    }

    private EstablishmentAccess UpsertEstablishmentAccess(
        AdminDbContext admin,
        EstablishmentAccess? access,
        StaffMember member,
        Guid establishmentId,
        EstablishmentRole role
    )
    {
        if (access is null)
        {
            access = new EstablishmentAccess(
                Guid.NewGuid(),
                member.OrganizationId,
                establishmentId,
                member.UserId,
                role,
                clock.GetUtcNow()
            );
            admin.EstablishmentAccesses.Add(access);
            return access;
        }

        access.Restore(role);
        return access;
    }

    private async Task<bool> ProfileUsedAsync(Guid clinic, Guid practitioner, CancellationToken ct)
    {
        return await db.Appointments.AnyAsync(
                x => x.ClinicId == clinic && x.PractitionerId == practitioner,
                ct
            )
            || await db.ClinicalRecords.AnyAsync(
                x => x.ClinicId == clinic && x.PractitionerId == practitioner,
                ct
            )
            || await db.PractitionerAvailability.AnyAsync(
                x => x.ClinicId == clinic && x.PractitionerId == practitioner,
                ct
            );
    }
}
