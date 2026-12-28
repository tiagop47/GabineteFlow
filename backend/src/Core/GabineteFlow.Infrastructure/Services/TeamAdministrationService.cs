using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Infrastructure.Services;

/// <summary>
/// Compatibility facade composing <see cref="IOrganizationEstablishmentService"/> and <see cref="ITeamMemberService"/>.
/// New consumers should inject the segregated contract directly (ISP).
/// </summary>
public sealed class TeamAdministrationService(
    IOrganizationEstablishmentService establishments,
    ITeamMemberService members
) : ITeamAdministrationService
{
    internal static (string Name, string? Email, EstablishmentRole Role) ValidateCreateRequest(
        CreateTeamMember request
    ) => TeamMemberService.ValidateCreateRequest(request);

    public Task<OrganizationEstablishmentView> CreateEstablishmentAsync(
        CreateOrganizationEstablishment request,
        CancellationToken ct
    ) => establishments.CreateEstablishmentAsync(request, ct);

    public Task<IReadOnlyList<OrganizationEstablishmentView>> ListEstablishmentsAsync(CancellationToken ct) =>
        establishments.ListEstablishmentsAsync(ct);

    public Task<OrganizationEstablishmentView> UpdateEstablishmentAsync(
        Guid id,
        UpdateOrganizationEstablishment request,
        CancellationToken ct
    ) => establishments.UpdateEstablishmentAsync(id, request, ct);

    public Task<PagedResult<TeamMemberView>> ListAsync(
        string? query,
        int page,
        int pageSize,
        CancellationToken ct,
        bool? active = null
    ) => members.ListAsync(query, page, pageSize, ct, active);

    public Task<TeamMemberView> CreateAsync(CreateTeamMember request, CancellationToken ct) =>
        members.CreateAsync(request, ct);

    public Task<TeamMemberView> EnsureLeaderMemberAsync(CancellationToken ct) =>
        members.EnsureLeaderMemberAsync(ct);

    public Task<TeamMemberView> UpdateAsync(Guid id, UpdateTeamMember request, CancellationToken ct) =>
        members.UpdateAsync(id, request, ct);

    public Task<TeamMemberView> AssignAsync(
        Guid id,
        Guid establishmentId,
        AssignTeamMember request,
        CancellationToken ct
    ) => members.AssignAsync(id, establishmentId, request, ct);

    public Task RevokeAsync(Guid id, Guid establishmentId, int version, CancellationToken ct) =>
        members.RevokeAsync(id, establishmentId, version, ct);

    public Task<TeamMemberView> SetPermissionsAsync(
        Guid id,
        SetTeamMemberPermissions request,
        CancellationToken ct
    ) => members.SetPermissionsAsync(id, request, ct);

    public Task DeleteAsync(Guid id, CancellationToken ct) => members.DeleteAsync(id, ct);

    public Task<string> ResetPasswordAsync(Guid id, CancellationToken ct) =>
        members.ResetPasswordAsync(id, ct);

    public Task<IReadOnlyList<AgendaProfileView>> ListAgendaProfilesAsync(
        Guid establishmentId,
        CancellationToken ct
    ) => members.ListAgendaProfilesAsync(establishmentId, ct);
}
