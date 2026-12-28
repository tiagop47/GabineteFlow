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
    int? MaxActiveUsers = null
);

public sealed record EstablishmentView(
    Guid Id,
    Guid OrganizationId,
    string Name,
    string TimeZone,
    bool Active,
    DateTimeOffset CreatedAt
);

public sealed record CreateEstablishmentRequest(string Name, string? TimeZone);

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

public sealed record SuspendSubscriptionRequest(string Reason);

public sealed record UserAccessView(
    Guid Id,
    Guid OrganizationId,
    Guid EstablishmentId,
    string UserId,
    EstablishmentRole Role,
    bool Active,
    DateTimeOffset GrantedAt
);

public sealed record AssociateUserRequest(string UserId, EstablishmentRole Role);

public sealed record CommercialAuditView(
    Guid Id,
    string ActorId,
    string Action,
    string TargetType,
    Guid TargetId,
    string? Details,
    DateTimeOffset CreatedAt
);

public sealed record ConfigureXdIntegrationRequest(
    string Name,
    string Host,
    int Port,
    string Database,
    string User,
    string? Password,
    int CustomerEntityType,
    bool ContactWriteEnabled = false
);

public sealed record ConfigureUSenditIntegrationRequest(
    string Name,
    string Username,
    string Password,
    string SenderName,
    string Mode,
    decimal PricePerSegmentPortugal,
    decimal PricePerSegmentInternational,
    int DailyLimitOrg,
    int DailyLimitPlatform
);

public sealed record ConfigureResendIntegrationRequest(
    string Name,
    string ApiKey,
    string FromEmail,
    string? FromName = null,
    string? ReplyTo = null,
    string? BaseUrl = null,
    string? WebhookSigningSecret = null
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
    string? ProviderDetail = null,
    bool HasResendWebhookSigningSecret = false
);

public sealed record TestIntegrationResult(
    bool Success,
    string Message,
    string? ServerVersion,
    int? UserCredits = null
);

public sealed record OrganizationUsageMetricsView(
    Guid OrganizationId,
    string LegalName,
    string? TradeName,
    string Status,
    int ActiveUsersCount,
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

public sealed record DockerContainerMetricView(
    string Id,
    string Name,
    string Image,
    string State, // "running", "restarting", "exited", etc.
    string Status, // "Up 3 hours (healthy)"
    bool IsHealthy,
    double CpuPercent,
    long MemoryUsageBytes,
    long MemoryLimitBytes,
    double MemoryPercent,
    long NetworkRxBytes,
    long NetworkTxBytes,
    long BlockIoReadBytes,
    long BlockIoWriteBytes,
    DateTimeOffset? StartedAt
);

public sealed record VpsHostResourceMetricView(
    string Hostname,
    string OsDescription,
    int CpuCoreCount,
    double HostMemoryTotalGb,
    double HostMemoryUsedGb,
    double HostMemoryPercent,
    double DiskTotalGb,
    double DiskFreeGb,
    double DiskUsedGb,
    double DiskPercent,
    long PostgresDatabaseSizeBytes,
    int PostgresActiveConnections,
    bool DockerDaemonConnected,
    string DockerDaemonVersion,
    string DockerConnectionSource, // e.g. "/var/run/docker.sock" or "SSH Tunnel (127.0.0.1:23750)" or "Host Local"
    IReadOnlyList<DockerContainerMetricView> Containers
);

/// <summary>One UTC day of real activity read from the clinic tables. No latency: nothing measures it yet.</summary>
public sealed record DailyMetricPointView(
    DateOnly Date,
    int AppointmentsCount,
    int PatientsCreatedCount,
    int CashMovementsCount,
    int OutboxMessagesCount,
    int AuditActionsCount
);

/// <summary>Real usage of one organization: appointments and delivered messages of the current month,
/// distinct days with audited actions in the last 30 days and actions in the last 7.</summary>
public sealed record OrganizationActivityView(
    int AppointmentsMonth,
    int SmsDeliveredMonth,
    int EmailsDeliveredMonth,
    int ActiveDaysLast30,
    int ActionsLast7Days,
    DateTimeOffset? LastActivityAt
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
    int PowerUsersCount,
    int RegularUsersCount,
    int DormantUsersCount,
    double StickinessPercentage,
    IReadOnlyList<OrganizationUsageMetricsView> OrganizationsUsage,
    VpsHostResourceMetricView? VpsInfrastructure = null,
    IReadOnlyList<DailyMetricPointView>? RealDailyTelemetry = null
);

public sealed record SubscriptionSummaryView(Guid Id, SubscriptionStatus Status, string? SuspensionReason);

public sealed record OrganizationModuleSummaryView(string ModuleCode, bool Active);

public sealed record OrganizationSubscriptionItemView(
    OrganizationView Organization,
    SubscriptionSummaryView? Subscription,
    IReadOnlyList<OrganizationModuleSummaryView> Modules
);

public sealed record SupportContactView(
    int Version,
    string? DisplayName,
    string? Phone,
    string? WhatsApp,
    string? Email,
    string? Schedule
)
{
    public bool Configured => DisplayName is not null;
}

public sealed record UpdateSupportContactRequest(
    int Version,
    string? DisplayName,
    string? Phone,
    string? WhatsApp,
    string? Email,
    string? Schedule
);

public sealed record ProvisionOrganizationRequest(
    string LegalName,
    string? TradeName,
    string? VatNumber,
    string InitialEstablishmentName,
    string TimeZone,
    bool EnableCommunicationsModule,
    string LeaderUserName
);

public sealed record ProvisionedOrganizationView(
    Guid OrganizationId,
    string DisplayName,
    string LeaderUserName,
    string TemporaryPassword
);

public sealed record USenditIntegrationEditView(
    Guid IntegrationId,
    string Name,
    string Username,
    string SenderName,
    string Mode,
    decimal PricePerSegmentPortugal,
    decimal PricePerSegmentInternational,
    int DailyLimitOrg,
    int DailyLimitPlatform
);

public sealed record ResendIntegrationEditView(
    Guid IntegrationId,
    string Name,
    string FromEmail,
    string? FromName,
    string? ReplyTo,
    string? BaseUrl
);

public sealed record IntegrationsPageSnapshotView(
    OrganizationView Company,
    IReadOnlyList<EstablishmentView> Establishments,
    IReadOnlyList<Guid> OpenUnknownSmsIds,
    string UnknownSmsConfirmation,
    USenditIntegrationEditView? USendit,
    ResendIntegrationEditView? Resend
);
