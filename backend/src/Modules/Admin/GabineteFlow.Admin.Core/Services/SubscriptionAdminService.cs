using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Domain.Commercial;

namespace GabineteFlow.Admin.Core.Services;

public sealed class SubscriptionAdminService(
    IAdminSubscriptionRepository subscriptions,
    IAdminAuditRepository audit,
    IAdminTransactionRunner transactions,
    TimeProvider clock
)
{
    public async Task<SubscriptionView> GetSubscriptionAsync(Guid organizationId, CancellationToken ct)
    {
        var sub =
            await subscriptions.GetSubscriptionByOrganizationAsync(organizationId, ct)
            ?? throw new AdminNotFoundException("Subscrição não encontrada para esta organização.");

        var modules = await subscriptions.ListModulesAsync(sub.Id, ct);
        var now = clock.GetUtcNow();

        return new SubscriptionView(
            sub.Id,
            sub.OrganizationId,
            sub.Status,
            sub.StartsAt,
            sub.CurrentPeriodEnd,
            sub.GracePeriodDays,
            sub.IsOperational(now),
            sub.SuspendedAt,
            sub.SuspensionReason,
            modules
                .Select(m => new SubscriptionModuleView(
                    m.Id,
                    m.ModuleCode,
                    m.Scope,
                    m.EstablishmentId,
                    m.Active,
                    m.EnabledAt
                ))
                .ToList()
        );
    }

    public async Task SuspendSubscriptionAsync(
        string actorId,
        Guid organizationId,
        SuspendSubscriptionRequest request,
        CancellationToken ct
    )
    {
        await transactions.ExecuteInTransactionAsync(
            async () =>
            {
                var sub =
                    await subscriptions.GetSubscriptionForUpdateAsync(organizationId, ct)
                    ?? throw new AdminNotFoundException("Subscrição não encontrada.");

                var now = clock.GetUtcNow();
                sub.Suspend(request.Reason, now);
                await subscriptions.UpdateSubscriptionAsync(sub, ct);

                await audit.AddAuditEntryAsync(
                    new CommercialAuditEntry(
                        Guid.NewGuid(),
                        actorId,
                        "Subscription.Suspended",
                        "Subscription",
                        sub.Id,
                        $"Reason={request.Reason}",
                        now
                    ),
                    ct
                );
            },
            ct
        );
    }

    public async Task ReactivateSubscriptionAsync(
        string actorId,
        Guid organizationId,
        DateTimeOffset? newPeriodEnd,
        CancellationToken ct
    )
    {
        await transactions.ExecuteInTransactionAsync(
            async () =>
            {
                var sub =
                    await subscriptions.GetSubscriptionForUpdateAsync(organizationId, ct)
                    ?? throw new AdminNotFoundException("Subscrição não encontrada.");

                var now = clock.GetUtcNow();
                sub.Reactivate(newPeriodEnd);
                await subscriptions.UpdateSubscriptionAsync(sub, ct);

                await audit.AddAuditEntryAsync(
                    new CommercialAuditEntry(
                        Guid.NewGuid(),
                        actorId,
                        "Subscription.Reactivated",
                        "Subscription",
                        sub.Id,
                        "Reativada pelo administrador",
                        now
                    ),
                    ct
                );
            },
            ct
        );
    }

    public async Task AssignModuleAsync(
        string actorId,
        Guid organizationId,
        AssignModuleRequest request,
        CancellationToken ct
    )
    {
        if (request.Scope != ModuleScope.Organization || request.EstablishmentId.HasValue)
        {
            throw new AdminDomainException(
                "Os módulos são atribuídos à organização inteira. Não indique um gabinete."
            );
        }

        var definition =
            ModuleCatalog.Find(request.ModuleCode)
            ?? throw new AdminDomainException("Módulo comercial desconhecido.");
        request = request with { ModuleCode = definition.Code };

        await transactions.ExecuteInTransactionAsync(
            async () =>
            {
                var sub =
                    await subscriptions.GetSubscriptionForUpdateAsync(organizationId, ct)
                    ?? throw new AdminNotFoundException("Subscrição não encontrada.");

                var modules = await subscriptions.ListModulesAsync(sub.Id, ct);
                var active = modules.Where(m => m.Active).Select(m => m.ModuleCode).ToArray();
                if (definition.Dependencies.Any(dependency => !ModuleCatalog.IsLicensed(active, dependency)))
                {
                    throw new AdminDomainException(
                        "Ative primeiro os módulos necessários: " + string.Join(", ", definition.Dependencies)
                    );
                }

                var existing = modules.FirstOrDefault(m =>
                    m.ModuleCode.Equals(request.ModuleCode, StringComparison.OrdinalIgnoreCase)
                    && m.Scope == ModuleScope.Organization
                    && m.EstablishmentId == request.EstablishmentId
                );

                var now = clock.GetUtcNow();
                if (existing is not null)
                {
                    existing.Activate();
                    await subscriptions.UpdateModuleAsync(existing, ct);
                }
                else
                {
                    var newModule = new SubscriptionModule(
                        Guid.NewGuid(),
                        sub.Id,
                        request.ModuleCode,
                        request.Scope,
                        request.EstablishmentId,
                        now
                    );
                    await subscriptions.AddModuleAsync(newModule, ct);
                }

                await audit.AddAuditEntryAsync(
                    new CommercialAuditEntry(
                        Guid.NewGuid(),
                        actorId,
                        "Module.Assigned",
                        "SubscriptionModule",
                        sub.Id,
                        $"ModuleCode={request.ModuleCode},Scope={request.Scope}",
                        now
                    ),
                    ct
                );
            },
            ct
        );
    }

    public async Task RevokeModuleAsync(
        string actorId,
        Guid organizationId,
        string moduleCode,
        Guid? establishmentId,
        CancellationToken ct
    )
    {
        await transactions.ExecuteInTransactionAsync(
            async () =>
            {
                var sub =
                    await subscriptions.GetSubscriptionForUpdateAsync(organizationId, ct)
                    ?? throw new AdminNotFoundException("Subscrição não encontrada.");

                var modules = await subscriptions.ListModulesAsync(sub.Id, ct);
                var matching = modules
                    .Where(m =>
                        m.ModuleCode.Equals(moduleCode, StringComparison.OrdinalIgnoreCase)
                        && m.EstablishmentId == establishmentId
                        && m.Active
                    )
                    .ToList();

                if (
                    modules.Any(m =>
                        m.Active
                        && ModuleCatalog
                            .Find(m.ModuleCode)
                            ?.Dependencies.Contains(moduleCode, StringComparer.OrdinalIgnoreCase) == true
                    )
                )
                {
                    throw new AdminDomainException("Desative primeiro os canais que dependem deste módulo.");
                }

                if (matching.Count > 0)
                {
                    var now = clock.GetUtcNow();
                    foreach (var existing in matching)
                    {
                        existing.Deactivate();
                        await subscriptions.UpdateModuleAsync(existing, ct);
                    }

                    await audit.AddAuditEntryAsync(
                        new CommercialAuditEntry(
                            Guid.NewGuid(),
                            actorId,
                            "Module.Revoked",
                            "SubscriptionModule",
                            sub.Id,
                            $"ModuleCode={moduleCode}",
                            now
                        ),
                        ct
                    );
                }
            },
            ct
        );
    }
}
