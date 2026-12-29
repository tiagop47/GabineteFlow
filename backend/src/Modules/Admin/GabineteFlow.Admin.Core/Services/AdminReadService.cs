using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Communications;

namespace GabineteFlow.Admin.Core.Services;

public sealed class AdminReadService(
    IAdminRepository repository,
    IntegrationSecretProtection? secretProtection = null
)
{
    public Task<IReadOnlyList<UserAccessView>> ListUserAccessesAsync(
        Guid organizationId,
        Guid? establishmentId,
        CancellationToken ct
    )
    {
        return repository.ListUserAccessViewsAsync(organizationId, establishmentId, ct);
    }

    public Task<IReadOnlyList<OrganizationView>> ListOrganizationsAsync(CancellationToken ct)
    {
        return repository.ListOrganizationsAsync(ct);
    }

    public async Task<bool> HasAnyOrganizationAsync(CancellationToken ct)
    {
        return (await repository.ListOrganizationsAsync(ct)).Count > 0;
    }

    public Task<OrganizationView?> GetOrganizationAsync(Guid id, CancellationToken ct)
    {
        return repository.GetOrganizationViewAsync(id, ct);
    }

    public Task<IReadOnlyList<EstablishmentView>> ListEstablishmentsAsync(
        Guid organizationId,
        CancellationToken ct
    )
    {
        return repository.ListEstablishmentsAsync(organizationId, ct);
    }

    public Task<EstablishmentView?> GetEstablishmentAsync(
        Guid organizationId,
        Guid establishmentId,
        CancellationToken ct
    )
    {
        return repository.GetEstablishmentViewAsync(organizationId, establishmentId, ct);
    }

    public Task<IReadOnlyList<CommercialAuditView>> ListAuditAsync(
        Guid? targetId,
        int limit,
        CancellationToken ct
    )
    {
        return repository.ListAuditEntriesAsync(targetId, limit, ct);
    }

    public Task<IReadOnlyList<DailyMetricPointView>> GetDailyTelemetryAsync(
        Guid? organizationId,
        int days,
        CancellationToken ct
    )
    {
        return repository.GetRealDailyTelemetryPointsAsync(organizationId, days, ct);
    }

    public async Task<
        IReadOnlyList<OrganizationSubscriptionItemView>
    > ListOrganizationsWithSubscriptionsAsync(CancellationToken ct)
    {
        var orgs = await repository.ListOrganizationsAsync(ct);
        var items = new List<OrganizationSubscriptionItemView>(orgs.Count);
        foreach (var org in orgs)
        {
            var sub = await repository.GetSubscriptionByOrganizationAsync(org.Id, ct);
            var modules = sub is not null
                ? (await repository.ListModulesAsync(sub.Id, ct))
                    .Where(m => m.Scope == ModuleScope.Organization && m.EstablishmentId is null)
                    .Select(m => new OrganizationModuleSummaryView(m.ModuleCode, m.Active))
                    .ToArray()
                : [];
            items.Add(
                new OrganizationSubscriptionItemView(
                    org,
                    sub is null
                        ? null
                        : new SubscriptionSummaryView(sub.Id, sub.Status, sub.SuspensionReason),
                    modules
                )
            );
        }

        return items;
    }

    public async Task<SupportContactView?> GetInstallationSupportContactAsync(CancellationToken ct)
    {
        var company = InstallationCompany.Resolve(await repository.ListOrganizationsAsync(ct));
        if (company is null)
        {
            return null;
        }

        var organization = await repository.GetOrganizationAsync(company.Id, ct);
        if (organization is null)
        {
            return null;
        }

        return new SupportContactView(
            organization.Version,
            organization.SupportDisplayName,
            organization.SupportPhone,
            organization.SupportWhatsApp,
            organization.SupportEmail,
            organization.SupportSchedule
        );
    }

    public async Task<OrganizationView?> ResolveInstallationCompanyAsync(CancellationToken ct)
    {
        return InstallationCompany.Resolve(await repository.ListOrganizationsAsync(ct));
    }

    public async Task<IntegrationsPageSnapshotView> LoadIntegrationsPageSnapshotAsync(
        OrganizationView company,
        IReadOnlyList<IntegrationConnectionView> integrations,
        bool loadSaved,
        CancellationToken ct
    )
    {
        var establishments = await repository.ListEstablishmentsAsync(company.Id, ct);
        var unknownIds = await repository.ListOpenUnknownSmsAsync(company.Id, ct);
        var confirmation = SmsOperatorDisposition.Confirmation(company.Id, unknownIds);

        USenditIntegrationEditView? uSendit = null;
        var existingUSendit = integrations.FirstOrDefault(x =>
            x.Provider == IntegrationProvider.USendit
            && x.Status != "Archived"
            && x.OrganizationId == company.Id
        );
        if (loadSaved && existingUSendit is not null)
        {
            var raw = await repository.GetIntegrationAsync(existingUSendit.Id, ct);
            if (raw is not null)
            {
                var cfg = IntegrationConfigSerializer.DeserializeUSendit(
                    raw.EncryptedConfiguration,
                    raw.OrganizationId,
                    secretProtection
                );
                if (cfg is not null)
                {
                    uSendit = new USenditIntegrationEditView(
                        existingUSendit.Id,
                        existingUSendit.Name,
                        cfg.Username,
                        cfg.SenderName,
                        cfg.Mode,
                        cfg.PricePerSegmentPortugal,
                        cfg.PricePerSegmentInternational,
                        cfg.DailyLimitOrg,
                        cfg.DailyLimitPlatform
                    );
                }
            }
        }

        ResendIntegrationEditView? resend = null;
        var existingResend = integrations.FirstOrDefault(x =>
            x.Provider == IntegrationProvider.Resend
            && x.Status != "Archived"
            && x.OrganizationId == company.Id
        );
        if (loadSaved && existingResend is not null)
        {
            var raw = await repository.GetIntegrationAsync(existingResend.Id, ct);
            if (raw is not null)
            {
                var cfg = IntegrationConfigSerializer.DeserializeResend(
                    raw.EncryptedConfiguration,
                    raw.OrganizationId,
                    secretProtection
                );
                if (cfg is not null)
                {
                    resend = new ResendIntegrationEditView(
                        existingResend.Id,
                        existingResend.Name,
                        cfg.FromEmail,
                        cfg.FromName,
                        cfg.ReplyTo,
                        cfg.BaseUrl
                    );
                }
            }
        }

        return new IntegrationsPageSnapshotView(
            company,
            establishments,
            unknownIds,
            confirmation,
            uSendit,
            resend
        );
    }
}
