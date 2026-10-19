namespace GabineteFlow.Application.Dtos;

public sealed record TenantExecutionContext(
    Guid OrganizationId,
    Guid EstablishmentId,
    string UserId,
    string UserRole,
    IReadOnlySet<string> ActiveModules,
    string OrganizationRole = "Member"
);

public enum TenantResolutionStatus
{
    Authorized,
    SelectionRequired,
    Forbidden,
    SubscriptionRestricted,
}

public sealed record TenantResolution(
    TenantResolutionStatus Status,
    TenantExecutionContext? Context = null,
    string? Reason = null
);
