using GabineteFlow.Admin.Domain.Enums;

namespace GabineteFlow.Admin.Core.Dtos;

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
