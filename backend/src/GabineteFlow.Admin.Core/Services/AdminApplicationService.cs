using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;

namespace GabineteFlow.Admin.Core.Services;

// Compatibility facade: existing consumers keep their public contract while use cases live in focused services.
public sealed class AdminApplicationService(
    IAdminRepository repository,
    TimeProvider clock,
    SubscriptionAdminService subscriptions,
    IntegrationAdminService integrations,
    IDockerTelemetryService? dockerTelemetry = null
)
{
    // Retain source compatibility for existing direct callers; the host injects the scoped services above.
    public AdminApplicationService(IAdminRepository repository, TimeProvider clock)
        : this(
            repository,
            clock,
            new SubscriptionAdminService(repository, clock),
            new IntegrationAdminService(repository, clock),
            null
        ) { }

    public async Task<OrganizationView> CreateOrganizationAsync(
        string actorId,
        CreateOrganizationRequest request,
        CancellationToken ct
    )
    {
        return await repository.ExecuteInTransactionAsync(
            async () =>
            {
                var now = clock.GetUtcNow();
                var orgId = Guid.NewGuid();
                var org = new Organization(
                    orgId,
                    request.LegalName,
                    request.TradeName,
                    request.VatNumber,
                    now
                );

                await repository.AddOrganizationAsync(org, ct);
                await repository.AddAuditEntryAsync(
                    new(
                        Guid.NewGuid(),
                        actorId,
                        "Organization.Created",
                        "Organization",
                        org.Id,
                        $"LegalName={org.LegalName}",
                        now
                    ),
                    ct
                );

                // Provision initial establishment
                var estId = Guid.NewGuid();
                var estName = string.IsNullOrWhiteSpace(request.InitialEstablishmentName)
                    ? "Sede"
                    : request.InitialEstablishmentName;
                var est = new Establishment(estId, org.Id, estName, request.TimeZone ?? "Europe/Lisbon", now);
                await repository.AddEstablishmentAsync(est, ct);
                await repository.AddAuditEntryAsync(
                    new(
                        Guid.NewGuid(),
                        actorId,
                        "Establishment.Created",
                        "Establishment",
                        est.Id,
                        $"Name={est.Name}",
                        now
                    ),
                    ct
                );

                // Provision administrator access so the creator / platform admin can operate this establishment
                var initialUser =
                    string.IsNullOrWhiteSpace(actorId) || actorId == "PlatformOwner" ? "admin" : actorId;
                var initialAccess = new EstablishmentAccess(
                    Guid.NewGuid(),
                    org.Id,
                    est.Id,
                    initialUser,
                    EstablishmentRole.Admin,
                    now
                );
                await repository.AddUserAccessAsync(initialAccess, ct);

                // Provision default subscription (Active with Core module)
                var subId = Guid.NewGuid();
                var maxUsers = request.MaxActiveUsers ?? 3;
                var sub = new Subscription(
                    subId,
                    org.Id,
                    SubscriptionStatus.Active,
                    now,
                    now.AddMonths(1),
                    maxUsers
                );
                await repository.AddSubscriptionAsync(sub, ct);

                var coreModule = new SubscriptionModule(
                    Guid.NewGuid(),
                    sub.Id,
                    "Core",
                    ModuleScope.Organization,
                    null,
                    now
                );
                await repository.AddModuleAsync(coreModule, ct);

                await repository.AddAuditEntryAsync(
                    new(
                        Guid.NewGuid(),
                        actorId,
                        "Subscription.Created",
                        "Subscription",
                        sub.Id,
                        $"Status={sub.Status},MaxUsers={sub.MaxActiveUsers}",
                        now
                    ),
                    ct
                );

                return new OrganizationView(
                    org.Id,
                    org.LegalName,
                    org.TradeName,
                    org.VatNumber,
                    org.Status,
                    org.CreatedAt
                );
            },
            ct
        );
    }

    public async Task<EstablishmentView> CreateEstablishmentAsync(
        string actorId,
        Guid organizationId,
        CreateEstablishmentRequest request,
        CancellationToken ct
    )
    {
        var org =
            await repository.GetOrganizationAsync(organizationId, ct)
            ?? throw new AdminNotFoundException("Organização não encontrada.");

        var now = clock.GetUtcNow();
        var est = new Establishment(
            Guid.NewGuid(),
            org.Id,
            request.Name,
            request.TimeZone ?? "Europe/Lisbon",
            now
        );
        await repository.AddEstablishmentAsync(est, ct);

        await repository.AddAuditEntryAsync(
            new(
                Guid.NewGuid(),
                actorId,
                "Establishment.Created",
                "Establishment",
                est.Id,
                $"Name={est.Name}",
                now
            ),
            ct
        );

        return new EstablishmentView(
            est.Id,
            est.OrganizationId,
            est.Name,
            est.TimeZone,
            est.Active,
            est.CreatedAt
        );
    }

    public Task<SubscriptionView> GetSubscriptionAsync(Guid organizationId, CancellationToken ct) =>
        subscriptions.GetSubscriptionAsync(organizationId, ct);

    public Task SuspendSubscriptionAsync(
        string actorId,
        Guid organizationId,
        SuspendSubscriptionRequest request,
        CancellationToken ct
    ) => subscriptions.SuspendSubscriptionAsync(actorId, organizationId, request, ct);

    public Task ReactivateSubscriptionAsync(
        string actorId,
        Guid organizationId,
        DateTimeOffset? newPeriodEnd,
        CancellationToken ct
    ) => subscriptions.ReactivateSubscriptionAsync(actorId, organizationId, newPeriodEnd, ct);

    public Task AssignModuleAsync(
        string actorId,
        Guid organizationId,
        AssignModuleRequest request,
        CancellationToken ct
    ) => subscriptions.AssignModuleAsync(actorId, organizationId, request, ct);

    public Task RevokeModuleAsync(
        string actorId,
        Guid organizationId,
        string moduleCode,
        Guid? establishmentId,
        CancellationToken ct
    ) => subscriptions.RevokeModuleAsync(actorId, organizationId, moduleCode, establishmentId, ct);

    public async Task<UserAccessView> AssociateUserAsync(
        string actorId,
        Guid organizationId,
        Guid establishmentId,
        AssociateUserRequest request,
        CancellationToken ct
    )
    {
        return await repository.ExecuteInTransactionAsync(
            async () =>
            {
                var est =
                    await repository.GetEstablishmentAsync(establishmentId, ct)
                    ?? throw new AdminNotFoundException("Estabelecimento não encontrado.");
                if (est.OrganizationId != organizationId)
                    throw new AdminConflictException("O estabelecimento não pertence à organização.");

                var sub =
                    await repository.GetSubscriptionForUpdateAsync(organizationId, ct)
                    ?? throw new AdminNotFoundException("Subscrição não encontrada.");

                var existingAccesses = await repository.ListUserAccessesByOrganizationAsync(
                    organizationId,
                    ct
                );
                var isUserAlreadyActiveInOrg = existingAccesses.Any(a =>
                    a.Active && a.UserId.Equals(request.UserId, StringComparison.OrdinalIgnoreCase)
                );

                if (!isUserAlreadyActiveInOrg)
                {
                    var activeDistinctUsers = await repository.CountDistinctActiveUsersInOrganizationAsync(
                        organizationId,
                        ct
                    );
                    if (activeDistinctUsers >= sub.MaxActiveUsers)
                        throw new SubscriptionLimitExceededException(
                            $"A organização atingiu o limite de {sub.MaxActiveUsers} contas ativas contratadas."
                        );
                }

                var current = await repository.GetUserAccessAsync(establishmentId, request.UserId, ct);
                var now = clock.GetUtcNow();
                if (current is not null)
                {
                    current.Restore(request.Role);
                    await repository.UpdateUserAccessAsync(current, ct);
                    return new UserAccessView(
                        current.Id,
                        current.OrganizationId,
                        current.EstablishmentId,
                        current.UserId,
                        current.Role,
                        current.Active,
                        current.GrantedAt
                    );
                }

                var access = new EstablishmentAccess(
                    Guid.NewGuid(),
                    organizationId,
                    establishmentId,
                    request.UserId,
                    request.Role,
                    now
                );
                await repository.AddUserAccessAsync(access, ct);

                await repository.AddAuditEntryAsync(
                    new(
                        Guid.NewGuid(),
                        actorId,
                        "UserAccess.Granted",
                        "EstablishmentAccess",
                        access.Id,
                        $"UserId={access.UserId},Role={access.Role}",
                        now
                    ),
                    ct
                );

                return new UserAccessView(
                    access.Id,
                    access.OrganizationId,
                    access.EstablishmentId,
                    access.UserId,
                    access.Role,
                    access.Active,
                    access.GrantedAt
                );
            },
            ct
        );
    }

    public async Task RevokeUserAccessAsync(
        string actorId,
        Guid organizationId,
        Guid establishmentId,
        string userId,
        CancellationToken ct
    )
    {
        var access =
            await repository.GetUserAccessAsync(establishmentId, userId, ct)
            ?? throw new AdminNotFoundException("Acesso de utilizador não encontrado.");

        if (access.OrganizationId != organizationId)
            throw new AdminConflictException("O acesso não pertence à organização especificada.");

        access.Revoke();
        await repository.UpdateUserAccessAsync(access, ct);

        var now = clock.GetUtcNow();
        await repository.AddAuditEntryAsync(
            new(
                Guid.NewGuid(),
                actorId,
                "UserAccess.Revoked",
                "EstablishmentAccess",
                access.Id,
                $"UserId={userId}",
                now
            ),
            ct
        );
    }

    public Task<IReadOnlyList<IntegrationConnectionView>> ListIntegrationsAsync(CancellationToken ct) =>
        integrations.ListIntegrationsAsync(ct);

    public Task<IntegrationConnectionView?> GetIntegrationAsync(Guid id, CancellationToken ct) =>
        integrations.GetIntegrationAsync(id, ct);

    public Task<IntegrationConnectionView> ConfigureXdIntegrationAsync(
        string actorId,
        Guid organizationId,
        Guid? integrationId,
        ConfigureXdIntegrationRequest request,
        IEnumerable<Guid> assignedEstablishmentIds,
        CancellationToken ct
    ) =>
        integrations.ConfigureXdIntegrationAsync(
            actorId,
            organizationId,
            integrationId,
            request,
            assignedEstablishmentIds,
            ct
        );

    public Task<TestIntegrationResult> TestXdIntegrationAsync(
        ConfigureXdIntegrationRequest request,
        CancellationToken ct
    ) => integrations.TestXdIntegrationAsync(request, ct);

    public Task<IntegrationConnectionView> ConfigureUSenditIntegrationAsync(
        string actorId,
        Guid organizationId,
        Guid? integrationId,
        ConfigureUSenditIntegrationRequest request,
        IEnumerable<Guid> assignedEstablishmentIds,
        CancellationToken ct
    ) =>
        integrations.ConfigureUSenditIntegrationAsync(
            actorId,
            organizationId,
            integrationId,
            request,
            assignedEstablishmentIds,
            ct
        );

    public Task<TestIntegrationResult> TestUSenditIntegrationAsync(
        ConfigureUSenditIntegrationRequest request,
        CancellationToken ct
    ) => integrations.TestUSenditIntegrationAsync(request, ct);

    public Task<IntegrationConnectionView> ConfigureMailgunIntegrationAsync(
        string actorId,
        Guid organizationId,
        Guid? integrationId,
        ConfigureMailgunIntegrationRequest request,
        IEnumerable<Guid> assignedEstablishmentIds,
        CancellationToken ct
    ) =>
        integrations.ConfigureMailgunIntegrationAsync(
            actorId,
            organizationId,
            integrationId,
            request,
            assignedEstablishmentIds,
            ct
        );

    public Task<TestIntegrationResult> TestMailgunIntegrationAsync(
        ConfigureMailgunIntegrationRequest request,
        CancellationToken ct
    ) => integrations.TestMailgunIntegrationAsync(request, ct);

    public Task DeleteIntegrationAsync(string actorId, Guid integrationId, CancellationToken ct) =>
        integrations.DeleteIntegrationAsync(actorId, integrationId, ct);

    public async Task<PlatformGlobalMetricsView> GetPlatformMetricsAsync(CancellationToken ct)
    {
        var orgs = await repository.ListOrganizationsAsync(ct);
        var now = clock.GetUtcNow();
        var usageList = new List<OrganizationUsageMetricsView>();
        // Every figure below comes from the database (clinic tables); none is estimated.
        var activity = await repository.GetOrganizationActivityAsync(now, ct);

        var totalAppointments = 0;
        var totalSms = 0;
        var totalEmails = 0;
        var totalActiveUsers = 0;
        var activeSubscriptions = 0;
        var totalEstablishments = 0;
        var atRiskCount = 0;
        var upsellCount = 0;
        var powerUsersCount = 0;
        var regularUsersCount = 0;
        var dormantUsersCount = 0;

        foreach (var org in orgs)
        {
            var sub = await repository.GetSubscriptionByOrganizationAsync(org.Id, ct);
            var activeUsers = await repository.CountDistinctActiveUsersInOrganizationAsync(org.Id, ct);
            var establishments = await repository.ListEstablishmentsAsync(org.Id, ct);
            var recentAudits = await repository.ListAuditEntriesAsync(org.Id, 1, ct);

            totalActiveUsers += activeUsers;
            totalEstablishments += establishments.Count;
            if (sub?.IsOperational(now) == true)
                activeSubscriptions++;

            var modules = sub is not null ? await repository.ListModulesAsync(sub.Id, ct) : [];
            var hasComms = modules.Any(m => m.ModuleCode == "Communications" && m.Active);
            var hasXd = modules.Any(m => m.ModuleCode == "Xd" && m.Active);

            var usage =
                activity.GetValueOrDefault(org.Id) ?? new OrganizationActivityView(0, 0, 0, 0, 0, null);
            var lastActivity =
                Latest(usage.LastActivityAt, recentAudits.FirstOrDefault()?.CreatedAt) ?? org.CreatedAt;
            var daysInactive = (now - lastActivity).TotalDays;

            string health;
            if (sub?.IsOperational(now) != true)
            {
                health = "Suspended";
            }
            else if (daysInactive > 7)
            {
                health = "AtRisk";
                atRiskCount++;
            }
            else if (daysInactive > 3)
            {
                health = "Attention";
            }
            else
            {
                health = "Active";
            }

            var maxUsers = sub?.MaxActiveUsers ?? 5;
            if (activeUsers >= maxUsers)
            {
                upsellCount++;
            }

            var operational = sub?.IsOperational(now) == true;
            var apptsMonth = usage.AppointmentsMonth;
            var smsMonth = usage.SmsDeliveredMonth;
            var emailsMonth = usage.EmailsDeliveredMonth;
            var activeDays = usage.ActiveDaysLast30;
            var weeklyActions = usage.ActionsLast7Days;
            // Adoption tier from real active days (audited actions) in the last 30 days.
            var adoptionTier =
                !operational || activeDays == 0 ? "Dormant"
                : activeDays >= 15 ? "PowerUser"
                : activeDays >= 6 ? "Regular"
                : "LowUsage";
            var retentionScore = Math.Round(activeDays / 30.0 * 100, 1);
            switch (adoptionTier)
            {
                case "PowerUser":
                    powerUsersCount++;
                    break;
                case "Dormant":
                    dormantUsersCount++;
                    break;
                default:
                    regularUsersCount++;
                    break;
            }

            totalAppointments += apptsMonth;
            totalSms += smsMonth;
            totalEmails += emailsMonth;

            usageList.Add(
                new OrganizationUsageMetricsView(
                    org.Id,
                    org.LegalName,
                    org.TradeName,
                    org.Status.ToString(),
                    activeUsers,
                    maxUsers,
                    establishments.Count,
                    hasComms,
                    hasXd,
                    smsMonth,
                    emailsMonth,
                    apptsMonth,
                    lastActivity,
                    health,
                    activeDays,
                    weeklyActions,
                    adoptionTier,
                    retentionScore
                )
            );
        }

        var activeOrgsCount = Math.Max(1, orgs.Count);
        var stickiness = Math.Round((double)(powerUsersCount + regularUsersCount) / activeOrgsCount * 100, 1);

        VpsHostResourceMetricView? vps = null;
        if (dockerTelemetry is not null)
        {
            try
            {
                vps = await dockerTelemetry.GetVpsHostAndDockerMetricsAsync(ct);
            }
            catch
            {
                // Telemetria graciosa
            }
        }

        var realDailyTelemetry = await repository.GetRealDailyTelemetryPointsAsync(null, 30, ct);

        return new PlatformGlobalMetricsView(
            orgs.Count,
            activeSubscriptions,
            totalEstablishments,
            totalActiveUsers,
            totalAppointments,
            totalSms,
            totalEmails,
            atRiskCount,
            upsellCount,
            powerUsersCount,
            regularUsersCount,
            dormantUsersCount,
            stickiness,
            usageList
                .OrderByDescending(u => u.ActiveDaysLast30)
                .ThenByDescending(u => u.ActiveUsersCount)
                .ToList(),
            vps,
            realDailyTelemetry
        );
    }

    private static DateTimeOffset? Latest(DateTimeOffset? a, DateTimeOffset? b) =>
        a is null ? b
        : b is null ? a
        : a > b ? a
        : b;
}
