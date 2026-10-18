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
    ModuleScope Scope = ModuleScope.Organization,
    Guid? EstablishmentId = null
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

public sealed record ConfigureXdIntegrationRequest(
    string Name,
    string Host,
    int Port,
    string Database,
    string User,
    string? Password,
    int CustomerEntityType
);

public sealed record ConfigureUSenditIntegrationRequest(
    string Name,
    string ApiKey,
    string? Username,
    string SenderName
);

public sealed record ConfigureMailgunIntegrationRequest(
    string Name,
    string ApiKey,
    string Domain,
    string Region,
    string FromEmail,
    string FromName
);

public sealed record IntegrationConnectionView(
    Guid Id,
    Guid OrganizationId,
    string OrganizationName,
    string Name,
    IntegrationProvider Provider,
    string Host,
    int Port,
    string Database,
    string User,
    int CustomerEntityType,
    string Status,
    string? LastError,
    DateTimeOffset? LastVerifiedAt,
    DateTimeOffset CreatedAt,
    IReadOnlyList<Guid> AssignedEstablishmentIds,
    IReadOnlyList<string> AssignedEstablishmentNames,
    string? ProviderDetail = null
);

public sealed record TestIntegrationResult(
    bool Success,
    string Message,
    string? ServerVersion
);

public sealed record OrganizationUsageMetricsView(
    Guid OrganizationId,
    string LegalName,
    string? TradeName,
    string Status,
    int ActiveUsersCount,
    int MaxActiveUsers,
    int EstablishmentsCount,
    bool HasCommunicationsModule,
    bool HasXdModule,
    int SmsSentMonthCount,
    int EmailsSentMonthCount,
    int AppointmentsMonthCount,
    DateTimeOffset? LastActivityAt,
    string HealthStatus, // "Active", "Attention", "Idle"
    int ActiveDaysLast30, // dias ativos nos últimos 30 dias
    int WeeklyActionsCount, // consultas/operações nos últimos 7 dias
    string AdoptionTier, // "PowerUser", "Regular", "LowUsage", "Dormant"
    double RetentionScore // 0 a 100%
);

public sealed record PlatformGlobalMetricsView(
    int TotalOrganizations,
    int ActiveSubscriptions,
    int TotalEstablishments,
    int TotalActiveUsers,
    int TotalAppointmentsMonth,
    int TotalSmsSentMonth,
    int TotalEmailsSentMonth,
    int AtRiskOrganizationsCount,
    int UpsellOpportunitiesCount,
    int PowerUsersCount,
    int RegularUsersCount,
    int DormantUsersCount,
    double StickinessPercentage,
    IReadOnlyList<OrganizationUsageMetricsView> OrganizationsUsage
);



