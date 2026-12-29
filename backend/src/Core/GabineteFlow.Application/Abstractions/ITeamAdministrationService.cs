using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

/// <summary>Segregated ISP contract for organization establishment management.</summary>
public interface IOrganizationEstablishmentService
{
    Task<OrganizationEstablishmentView> CreateEstablishmentAsync(
        CreateOrganizationEstablishment request,
        CancellationToken ct
    );

    Task<IReadOnlyList<OrganizationEstablishmentView>> ListEstablishmentsAsync(CancellationToken ct);

    Task<OrganizationEstablishmentView> UpdateEstablishmentAsync(
        Guid id,
        UpdateOrganizationEstablishment request,
        CancellationToken ct
    );
}

/// <summary>Segregated ISP contract for team member lifecycle, assignments and permissions.</summary>
public interface ITeamMemberService
{
    Task<PagedResult<TeamMemberView>> ListAsync(
        string? query,
        int page,
        int pageSize,
        CancellationToken ct,
        bool? active = null
    );

    Task<TeamMemberView> CreateAsync(CreateTeamMember request, CancellationToken ct);
    Task<TeamMemberView> EnsureLeaderMemberAsync(CancellationToken ct);
    Task<TeamMemberView> UpdateAsync(Guid id, UpdateTeamMember request, CancellationToken ct);

    Task<TeamMemberView> AssignAsync(
        Guid id,
        Guid establishmentId,
        AssignTeamMember request,
        CancellationToken ct
    );

    Task RevokeAsync(Guid id, Guid establishmentId, int version, CancellationToken ct);
    Task<TeamMemberView> SetPermissionsAsync(Guid id, SetTeamMemberPermissions request, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<string> ResetPasswordAsync(Guid id, CancellationToken ct);

    Task<IReadOnlyList<AgendaProfileView>> ListAgendaProfilesAsync(
        Guid establishmentId,
        CancellationToken ct
    );
}

/// <summary>
///     Composed facade for organization team and establishment administration.
///     New consumers should inject <see cref="IOrganizationEstablishmentService" /> or <see cref="ITeamMemberService" />
///     (ISP).
/// </summary>
public interface ITeamAdministrationService : IOrganizationEstablishmentService, ITeamMemberService;
