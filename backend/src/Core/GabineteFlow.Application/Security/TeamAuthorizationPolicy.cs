using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Security;

/// <summary>
/// Application-level authorization rules for organization team and establishment administration.
/// </summary>
public static class TeamAuthorizationPolicy
{
    public static EstablishmentExecutionContext RequireOrganizationLeader(
        EstablishmentExecutionContext? tenant
    ) =>
        tenant is { OrganizationRole: "Leader" } leader
            ? leader
            : throw new UnauthorizedAccessException("Só o líder da organização pode gerir a equipa.");
}
