namespace GabineteFlow.Application.Dtos;

public sealed record EstablishmentExecutionContext(
    Guid OrganizationId,
    Guid EstablishmentId,
    string UserId,
    string UserRole,
    IReadOnlySet<string> ActiveModules,
    string OrganizationRole = "Member"
);

public enum EstablishmentAccessStatus
{
    Authorized,
    SelectionRequired,
    Forbidden,
    SubscriptionRestricted,
}

public sealed record EstablishmentAccessResult(
    EstablishmentAccessStatus Status,
    EstablishmentExecutionContext? Context = null,
    string? Reason = null
);
