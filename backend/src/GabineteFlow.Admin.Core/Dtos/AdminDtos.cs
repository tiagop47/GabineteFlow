using GabineteFlow.Admin.Domain.Enums;

namespace GabineteFlow.Admin.Core.Dtos;

public sealed record OrganizationView(
    Guid Id,
    string LegalName,
    string? TradeName,
    string? VatNumber,
    OrganizationStatus Status,
    DateTimeOffset CreatedAt
);

public sealed record CreateOrganizationRequest(
    string LegalName,
    string? TradeName,
    string? VatNumber,
    string? InitialEstablishmentName,
    string? TimeZone,
    int? MaxActiveUsers
);

public sealed record UpdateOrganizationRequest(
    string LegalName,
    string? TradeName,
    string? VatNumber
);

public sealed record EstablishmentView(
    Guid Id,
    Guid OrganizationId,
    string Name,
    string TimeZone,
    bool Active,
    DateTimeOffset CreatedAt
);

public sealed record CreateEstablishmentRequest(
    string Name,
    string? TimeZone
);

public sealed record UpdateEstablishmentRequest(
    string Name,
    string TimeZone
);

public sealed record SubscriptionModuleView(
    Guid Id,
    string ModuleCode,
    ModuleScope Scope,
    Guid? EstablishmentId,
    bool Active,
    DateTimeOffset EnabledAt
);

public sealed record SubscriptionView(
    Guid Id,
    Guid OrganizationId,
    SubscriptionStatus Status,
    DateTimeOffset StartsAt,
    DateTimeOffset CurrentPeriodEnd,
    int MaxActiveUsers,
    int GracePeriodDays,
    bool IsOperational,
    DateTimeOffset? SuspendedAt,
    string? SuspensionReason,
    IReadOnlyList<SubscriptionModuleView> Modules
);

public sealed record AssignModuleRequest(
    string ModuleCode,
    ModuleScope Scope,
    Guid? EstablishmentId
);

public sealed record SuspendSubscriptionRequest(
    string Reason
);

public sealed record UserAccessView(
    Guid Id,
    Guid OrganizationId,
    Guid EstablishmentId,
    string UserId,
    EstablishmentRole Role,
    bool Active,
    DateTimeOffset GrantedAt
);

public sealed record AssociateUserRequest(
    string UserId,
    EstablishmentRole Role
);

public sealed record CommercialAuditView(
    Guid Id,
    string ActorId,
    string Action,
    string TargetType,
    Guid TargetId,
    string? Details,
    DateTimeOffset CreatedAt
);

public sealed record ModuleEntitlement(
    string ModuleCode,
    bool IsGranted,
    string? RestrictionReason
);
