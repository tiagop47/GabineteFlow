using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Domain.Commercial;

namespace GabineteFlow.Admin.Core.Services;

public sealed class SubscriptionAdminService(IAdminRepository repository, TimeProvider clock)
{
    public async Task<SubscriptionView> GetSubscriptionAsync(Guid organizationId, CancellationToken ct)
    {
        var sub =
            await repository.GetSubscriptionByOrganizationAsync(organizationId, ct)
            ?? throw new AdminNotFoundException("Subscrição não encontrada para esta organização.");

        var modules = await repository.ListModulesAsync(sub.Id, ct);
        var now = clock.GetUtcNow();

        return new SubscriptionView(
            sub.Id,
            sub.OrganizationId,
            sub.Status,
            sub.StartsAt,
            sub.CurrentPeriodEnd,
            sub.MaxActiveUsers,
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
        var sub =
            await repository.GetSubscriptionByOrganizationAsync(organizationId, ct)
            ?? throw new AdminNotFoundException("Subscrição não encontrada.");

        var now = clock.GetUtcNow();
        sub.Suspend(request.Reason, now);
        await repository.UpdateSubscriptionAsync(sub, ct);

        await repository.AddAuditEntryAsync(
            new(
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
    }

    public async Task ReactivateSubscriptionAsync(
        string actorId,
        Guid organizationId,
        DateTimeOffset? newPeriodEnd,
        CancellationToken ct
    )
    {
        var sub =
            await repository.GetSubscriptionByOrganizationAsync(organizationId, ct)
            ?? throw new AdminNotFoundException("Subscrição não encontrada.");

        var now = clock.GetUtcNow();
        sub.Reactivate(newPeriodEnd);
        await repository.UpdateSubscriptionAsync(sub, ct);

        await repository.AddAuditEntryAsync(
            new(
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
    }

    public async Task AssignModuleAsync(
        string actorId,
        Guid organizationId,
        AssignModuleRequest request,
        CancellationToken ct
    )
    {
        if (request.Scope != ModuleScope.Organization || request.EstablishmentId.HasValue)
            throw new AdminDomainException(
                "Os módulos são atribuídos à organização inteira. Não indique um gabinete."
            );
        var sub =
            await repository.GetSubscriptionByOrganizationAsync(organizationId, ct)
            ?? throw new AdminNotFoundException("Subscrição não encontrada.");

        var definition =
            ModuleCatalog.Find(request.ModuleCode)
            ?? throw new AdminDomainException("Módulo comercial desconhecido.");
        var active = (await repository.ListModulesAsync(sub.Id, ct))
            .Where(m => m.Active)
            .Select(m => m.ModuleCode)
            .ToArray();
        if (definition.Dependencies.Any(dependency => !ModuleCatalog.IsLicensed(active, dependency)))
            throw new AdminDomainException(
                "Ative primeiro os módulos necessários: " + string.Join(", ", definition.Dependencies)
            );
        request = request with { ModuleCode = definition.Code };
        var existing = (await repository.ListModulesAsync(sub.Id, ct)).FirstOrDefault(m =>
            m.ModuleCode.Equals(request.ModuleCode, StringComparison.OrdinalIgnoreCase)
            && m.Scope == ModuleScope.Organization
            && m.EstablishmentId == request.EstablishmentId
        );

        var now = clock.GetUtcNow();
        if (existing is not null)
        {
            existing.Activate();
            await repository.UpdateModuleAsync(existing, ct);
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
            await repository.AddModuleAsync(newModule, ct);
        }

        await repository.AddAuditEntryAsync(
            new(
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
    }

    public async Task RevokeModuleAsync(
        string actorId,
        Guid organizationId,
        string moduleCode,
        Guid? establishmentId,
        CancellationToken ct
    )
    {
        var sub =
            await repository.GetSubscriptionByOrganizationAsync(organizationId, ct)
            ?? throw new AdminNotFoundException("Subscrição não encontrada.");

        var modules = await repository.ListModulesAsync(sub.Id, ct);
        var existing = modules.FirstOrDefault(m =>
            m.ModuleCode.Equals(moduleCode, StringComparison.OrdinalIgnoreCase)
            && m.EstablishmentId == establishmentId
        );

        if (
            modules.Any(m =>
                m.Active
                && ModuleCatalog
                    .Find(m.ModuleCode)
                    ?.Dependencies.Contains(moduleCode, StringComparer.OrdinalIgnoreCase) == true
            )
        )
            throw new AdminDomainException("Desative primeiro os canais que dependem deste módulo.");
        if (existing is not null && existing.Active)
        {
            var now = clock.GetUtcNow();
            existing.Deactivate();
            await repository.UpdateModuleAsync(existing, ct);

            await repository.AddAuditEntryAsync(
                new(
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
    }
}
