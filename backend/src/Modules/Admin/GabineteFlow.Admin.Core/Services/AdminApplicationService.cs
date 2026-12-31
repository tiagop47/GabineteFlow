using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Domain.Commercial;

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
            new SubscriptionAdminService(repository, repository, repository, clock),
            new IntegrationAdminService(repository, repository, repository, repository, repository, clock),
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
                if (InstallationCompany.Resolve(await repository.ListOrganizationsAsync(ct)) is not null)
                {
                    throw new AdminConflictException("A empresa desta instalação já está configurada.");
                }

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
                    new CommercialAuditEntry(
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
                    new CommercialAuditEntry(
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

                // No access is granted here: the platform owner is not a clinic account. The organization's first
                // account is its leader, provisioned with ClinicAccountService.ProvisionLeaderAsync.

                // Provision default subscription (Active with Core module)
                var subId = Guid.NewGuid();
                var sub = new Subscription(subId, org.Id, SubscriptionStatus.Active, now, now.AddMonths(1));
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
                    new CommercialAuditEntry(
                        Guid.NewGuid(),
                        actorId,
                        "Subscription.Created",
                        "Subscription",
                        sub.Id,
                        $"Status={sub.Status}",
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
        return await repository.ExecuteInTransactionAsync(
            async () =>
            {
                var org =
                    await repository.GetOrganizationAsync(organizationId, ct)
                    ?? throw new AdminNotFoundException("Organização não encontrada.");
                await repository.GetSubscriptionForUpdateAsync(organizationId, ct);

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
                    new CommercialAuditEntry(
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
            },
            ct
        );
    }

    public Task<SubscriptionView> GetSubscriptionAsync(Guid organizationId, CancellationToken ct)
    {
        return subscriptions.GetSubscriptionAsync(organizationId, ct);
    }

    public Task SuspendSubscriptionAsync(
        string actorId,
        Guid organizationId,
        SuspendSubscriptionRequest request,
        CancellationToken ct
    )
    {
        return subscriptions.SuspendSubscriptionAsync(actorId, organizationId, request, ct);
    }

    public Task ReactivateSubscriptionAsync(
        string actorId,
        Guid organizationId,
        DateTimeOffset? newPeriodEnd,
        CancellationToken ct
    )
    {
        return subscriptions.ReactivateSubscriptionAsync(actorId, organizationId, newPeriodEnd, ct);
    }

    public Task AssignModuleAsync(
        string actorId,
        Guid organizationId,
        AssignModuleRequest request,
        CancellationToken ct
    )
    {
        return subscriptions.AssignModuleAsync(actorId, organizationId, request, ct);
    }

    public Task RevokeModuleAsync(
        string actorId,
        Guid organizationId,
        string moduleCode,
        Guid? establishmentId,
        CancellationToken ct
    )
    {
        return subscriptions.RevokeModuleAsync(actorId, organizationId, moduleCode, establishmentId, ct);
    }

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
                {
                    throw new AdminConflictException("O estabelecimento não pertence à organização.");
                }

                _ =
                    await repository.GetSubscriptionForUpdateAsync(organizationId, ct)
                    ?? throw new AdminNotFoundException("Subscrição não encontrada.");

                var current = await repository.GetUserAccessAsync(establishmentId, request.UserId, ct);
                var now = clock.GetUtcNow();
                if (current is not null)
                {
                    var wasActive = current.Active;
                    var previousRole = current.Role;
                    current.Restore(request.Role);
                    await repository.UpdateUserAccessAsync(current, ct);

                    if (!wasActive)
                    {
                        await repository.AddAuditEntryAsync(
                            new CommercialAuditEntry(
                                Guid.NewGuid(),
                                actorId,
                                "UserAccess.Reactivated",
                                "EstablishmentAccess",
                                current.Id,
                                $"UserId={current.UserId},Role={current.Role}",
                                now
                            ),
                            ct
                        );
                    }

                    if (previousRole != current.Role)
                    {
                        await repository.AddAuditEntryAsync(
                            new CommercialAuditEntry(
                                Guid.NewGuid(),
                                actorId,
                                "UserAccess.RoleChanged",
                                "EstablishmentAccess",
                                current.Id,
                                $"UserId={current.UserId},OldRole={previousRole},NewRole={current.Role}",
                                now
                            ),
                            ct
                        );
                    }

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
                    new CommercialAuditEntry(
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
        await repository.ExecuteInTransactionAsync(
            async () =>
            {
                await repository.GetSubscriptionForUpdateAsync(organizationId, ct);
                var access =
                    await repository.GetUserAccessAsync(establishmentId, userId, ct)
                    ?? throw new AdminNotFoundException("Acesso de utilizador não encontrado.");

                if (access.OrganizationId != organizationId)
                {
                    throw new AdminConflictException("O acesso não pertence à organização especificada.");
                }

                access.Revoke();
                await repository.UpdateUserAccessAsync(access, ct);

                var now = clock.GetUtcNow();
                await repository.AddAuditEntryAsync(
                    new CommercialAuditEntry(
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
            },
            ct
        );
    }

    public Task<IReadOnlyList<IntegrationConnectionView>> ListIntegrationsAsync(CancellationToken ct)
    {
        return integrations.ListIntegrationsAsync(ct);
    }

    public Task<IntegrationConnectionView?> GetIntegrationAsync(Guid id, CancellationToken ct)
    {
        return integrations.GetIntegrationAsync(id, ct);
    }

    public Task<IntegrationConnectionView> ConfigureXdIntegrationAsync(
        string actorId,
        Guid organizationId,
        Guid? integrationId,
        ConfigureXdIntegrationRequest request,
        IEnumerable<Guid> assignedEstablishmentIds,
        CancellationToken ct
    )
    {
        return integrations.ConfigureXdIntegrationAsync(
            actorId,
            organizationId,
            integrationId,
            request,
            assignedEstablishmentIds,
            ct
        );
    }

    public Task<TestIntegrationResult> TestXdIntegrationAsync(
        ConfigureXdIntegrationRequest request,
        CancellationToken ct
    )
    {
        return integrations.TestXdIntegrationAsync(request, ct);
    }

    public Task<IntegrationConnectionView> ConfigureUSenditIntegrationAsync(
        string actorId,
        Guid organizationId,
        Guid? integrationId,
        ConfigureUSenditIntegrationRequest request,
        CancellationToken ct
    )
    {
        return integrations.ConfigureUSenditIntegrationAsync(
            actorId,
            organizationId,
            integrationId,
            request,
            ct
        );
    }

    public Task<TestIntegrationResult> TestUSenditIntegrationAsync(
        ConfigureUSenditIntegrationRequest request,
        CancellationToken ct
    )
    {
        return integrations.TestUSenditIntegrationAsync(request, ct);
    }

    public Task<IntegrationConnectionView> ConfigureResendIntegrationAsync(
        string actorId,
        Guid organizationId,
        Guid? integrationId,
        ConfigureResendIntegrationRequest request,
        CancellationToken ct
    )
    {
        return integrations.ConfigureResendIntegrationAsync(
            actorId,
            organizationId,
            integrationId,
            request,
            ct
        );
    }

    public Task<int> CloseUnknownSmsWithoutResendAsync(
        string actorId,
        Guid organizationId,
        string confirmation,
        CancellationToken ct
    )
    {
        return integrations.CloseUnknownSmsWithoutResendAsync(actorId, organizationId, confirmation, ct);
    }

    public Task DeleteIntegrationAsync(string actorId, Guid integrationId, CancellationToken ct)
    {
        return integrations.DeleteIntegrationAsync(actorId, integrationId, ct);
    }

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
            {
                activeSubscriptions++;
            }

            var modules = sub is not null ? await repository.ListModulesAsync(sub.Id, ct) : [];
            var hasComms = modules.Any(m => m.ModuleCode == "Communications" && m.Active);
            var hasXd = modules.Any(m => m.ModuleCode == ModuleCatalog.XdSync && m.Active);

            var usage =
                activity.GetValueOrDefault(org.Id) ?? new OrganizationActivityView(0, 0, 0, 0, 0, null);
            var lastActivity =
                Latest(
                    usage.LastActivityAt,
                    recentAudits.Count > 0 ? recentAudits[0].CreatedAt : (DateTimeOffset?)null
                ) ?? org.CreatedAt;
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

    public async Task<bool> RenameOrganizationAsync(
        string actorId,
        Guid organizationId,
        string? displayName,
        CancellationToken ct
    )
    {
        return await repository.ExecuteInTransactionAsync(
            async () =>
            {
                await repository.GetSubscriptionForUpdateAsync(organizationId, ct);
                var organization = await repository.GetOrganizationAsync(organizationId, ct);
                if (organization is null)
                {
                    return false;
                }

                organization.UpdateDetails(organization.LegalName, displayName, organization.VatNumber);
                await repository.UpdateOrganizationAsync(organization, ct);
                await repository.AddAuditEntryAsync(
                    new CommercialAuditEntry(
                        Guid.NewGuid(),
                        actorId,
                        "Organization.DisplayNameChanged",
                        "Organization",
                        organization.Id,
                        $"TradeName={organization.TradeName}",
                        clock.GetUtcNow()
                    ),
                    ct
                );
                return true;
            },
            ct
        );
    }

    public Task<bool> UpdateInstallationSupportContactAsync(
        string actorId,
        UpdateSupportContactRequest request,
        CancellationToken ct
    )
    {
        return repository.ExecuteInTransactionAsync(
            async () =>
            {
                var company = InstallationCompany.Resolve(await repository.ListOrganizationsAsync(ct));
                if (company is null)
                {
                    return false;
                }

                // Same lock as the other company edits, so two saves never interleave.
                await repository.GetSubscriptionForUpdateAsync(company.Id, ct);
                var organization =
                    await repository.GetOrganizationAsync(company.Id, ct)
                    ?? throw new AdminNotFoundException();
                if (organization.Version != request.Version)
                {
                    throw new AdminConflictException(
                        "A empresa foi alterada entretanto. Recarregue a página e repita."
                    );
                }

                organization.UpdateSupportContact(
                    request.DisplayName,
                    request.Phone,
                    request.WhatsApp,
                    request.Email,
                    request.Schedule
                );
                await repository.UpdateOrganizationAsync(organization, ct);
                // Flags only: the contact itself stays out of the audit trail.
                await repository.AddAuditEntryAsync(
                    new CommercialAuditEntry(
                        Guid.NewGuid(),
                        actorId,
                        "Organization.SupportContactUpdated",
                        "Organization",
                        organization.Id,
                        $"Configured={organization.SupportDisplayName is not null};"
                            + $"Phone={organization.SupportPhone is not null};"
                            + $"WhatsApp={organization.SupportWhatsApp is not null};"
                            + $"Email={organization.SupportEmail is not null};"
                            + $"Schedule={organization.SupportSchedule is not null}",
                        clock.GetUtcNow()
                    ),
                    ct
                );
                return true;
            },
            ct
        );
    }

    private static DateTimeOffset? Latest(DateTimeOffset? a, DateTimeOffset? b)
    {
        return a is null ? b
            : b is null ? a
            : a > b ? a
            : b;
    }
}
