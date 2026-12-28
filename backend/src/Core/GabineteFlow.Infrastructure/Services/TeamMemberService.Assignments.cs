using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Infrastructure.Services;

public sealed partial class TeamMemberService
{
    private TeamAssignmentCoordinator? assignments;

    private TeamAssignmentCoordinator Assignments =>
        assignments ??= new(db, scope, clock, Audit, ViewAsync);

    public Task<TeamMemberView> AssignAsync(
        Guid id,
        Guid establishmentId,
        AssignTeamMember request,
        CancellationToken ct
    ) => Assignments.AssignAsync(id, establishmentId, request, ct);

    public Task RevokeAsync(Guid id, Guid establishmentId, int version, CancellationToken ct) =>
        Assignments.RevokeAsync(id, establishmentId, version, ct);

    internal static EstablishmentRole ParseRole(string? role) => TeamAssignmentCoordinator.ParseRole(role);
}
