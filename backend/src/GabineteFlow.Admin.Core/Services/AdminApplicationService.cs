using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;

namespace GabineteFlow.Admin.Core.Services;

public sealed class AdminApplicationService(
    IAdminRepository repository,
    TimeProvider clock
)
{
    public async Task<OrganizationView> CreateOrganizationAsync(
        string actorId,
        CreateOrganizationRequest request,
        CancellationToken ct
    )
    {
        return await repository.ExecuteInTransactionAsync(async () =>
        {
            var now = clock.GetUtcNow();
            var orgId = Guid.NewGuid();
            var org = new Organization(orgId, request.LegalName, request.TradeName, request.VatNumber, now);

            await repository.AddOrganizationAsync(org, ct);
            await repository.AddAuditEntryAsync(
                new(Guid.NewGuid(), actorId, "Organization.Created", "Organization", org.Id, $"LegalName={org.LegalName}", now),
                ct
            );

            // Provision initial establishment
            var estId = Guid.NewGuid();
            var estName = string.IsNullOrWhiteSpace(request.InitialEstablishmentName) ? "Sede" : request.InitialEstablishmentName;
            var est = new Establishment(estId, org.Id, estName, request.TimeZone ?? "Europe/Lisbon", now);
            await repository.AddEstablishmentAsync(est, ct);
            await repository.AddAuditEntryAsync(
                new(Guid.NewGuid(), actorId, "Establishment.Created", "Establishment", est.Id, $"Name={est.Name}", now),
                ct
            );

            // Provision default subscription (Active with Core module)
            var subId = Guid.NewGuid();
            var maxUsers = request.MaxActiveUsers ?? 3;
            var sub = new Subscription(subId, org.Id, SubscriptionStatus.Active, now, now.AddMonths(1), maxUsers);
            await repository.AddSubscriptionAsync(sub, ct);

            var coreModule = new SubscriptionModule(Guid.NewGuid(), sub.Id, "Core", ModuleScope.Organization, null, now);
            await repository.AddModuleAsync(coreModule, ct);

            await repository.AddAuditEntryAsync(
                new(Guid.NewGuid(), actorId, "Subscription.Created", "Subscription", sub.Id, $"Status={sub.Status},MaxUsers={sub.MaxActiveUsers}", now),
                ct
            );

            return new OrganizationView(org.Id, org.LegalName, org.TradeName, org.VatNumber, org.Status, org.CreatedAt);
        }, ct);
    }

    public async Task<EstablishmentView> CreateEstablishmentAsync(
        string actorId,
        Guid organizationId,
        CreateEstablishmentRequest request,
        CancellationToken ct
    )
    {
        var org = await repository.GetOrganizationAsync(organizationId, ct)
            ?? throw new AdminNotFoundException("Organização não encontrada.");

        var now = clock.GetUtcNow();
        var est = new Establishment(Guid.NewGuid(), org.Id, request.Name, request.TimeZone ?? "Europe/Lisbon", now);
        await repository.AddEstablishmentAsync(est, ct);

        await repository.AddAuditEntryAsync(
            new(Guid.NewGuid(), actorId, "Establishment.Created", "Establishment", est.Id, $"Name={est.Name}", now),
            ct
        );

        return new EstablishmentView(est.Id, est.OrganizationId, est.Name, est.TimeZone, est.Active, est.CreatedAt);
    }

    public async Task<SubscriptionView> GetSubscriptionAsync(Guid organizationId, CancellationToken ct)
    {
        var sub = await repository.GetSubscriptionByOrganizationAsync(organizationId, ct)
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
            modules.Select(m => new SubscriptionModuleView(m.Id, m.ModuleCode, m.Scope, m.EstablishmentId, m.Active, m.EnabledAt)).ToList()
        );
    }

    public async Task SuspendSubscriptionAsync(
        string actorId,
        Guid organizationId,
        SuspendSubscriptionRequest request,
        CancellationToken ct
    )
    {
        var sub = await repository.GetSubscriptionByOrganizationAsync(organizationId, ct)
            ?? throw new AdminNotFoundException("Subscrição não encontrada.");

        var now = clock.GetUtcNow();
        sub.Suspend(request.Reason, now);
        await repository.UpdateSubscriptionAsync(sub, ct);

        await repository.AddAuditEntryAsync(
            new(Guid.NewGuid(), actorId, "Subscription.Suspended", "Subscription", sub.Id, $"Reason={request.Reason}", now),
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
        var sub = await repository.GetSubscriptionByOrganizationAsync(organizationId, ct)
            ?? throw new AdminNotFoundException("Subscrição não encontrada.");

        var now = clock.GetUtcNow();
        sub.Reactivate(newPeriodEnd);
        await repository.UpdateSubscriptionAsync(sub, ct);

        await repository.AddAuditEntryAsync(
            new(Guid.NewGuid(), actorId, "Subscription.Reactivated", "Subscription", sub.Id, "Reativada pelo administrador", now),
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
        var sub = await repository.GetSubscriptionByOrganizationAsync(organizationId, ct)
            ?? throw new AdminNotFoundException("Subscrição não encontrada.");

        if (request.Scope == ModuleScope.Establishment && request.EstablishmentId.HasValue)
        {
            var est = await repository.GetEstablishmentAsync(request.EstablishmentId.Value, ct)
                ?? throw new AdminNotFoundException("Estabelecimento não encontrado.");
            if (est.OrganizationId != organizationId)
                throw new AdminConflictException("O estabelecimento não pertence à organização especificada.");
        }

        var existing = (await repository.ListModulesAsync(sub.Id, ct))
            .FirstOrDefault(m => m.ModuleCode.Equals(request.ModuleCode, StringComparison.OrdinalIgnoreCase) && m.EstablishmentId == request.EstablishmentId);

        var now = clock.GetUtcNow();
        if (existing is not null)
        {
            existing.Activate();
            await repository.UpdateModuleAsync(existing, ct);
        }
        else
        {
            var newModule = new SubscriptionModule(Guid.NewGuid(), sub.Id, request.ModuleCode, request.Scope, request.EstablishmentId, now);
            await repository.AddModuleAsync(newModule, ct);
        }

        await repository.AddAuditEntryAsync(
            new(Guid.NewGuid(), actorId, "Module.Assigned", "SubscriptionModule", sub.Id, $"ModuleCode={request.ModuleCode},Scope={request.Scope}", now),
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
        var sub = await repository.GetSubscriptionByOrganizationAsync(organizationId, ct)
            ?? throw new AdminNotFoundException("Subscrição não encontrada.");

        var modules = await repository.ListModulesAsync(sub.Id, ct);
        var existing = modules.FirstOrDefault(m =>
            m.ModuleCode.Equals(moduleCode, StringComparison.OrdinalIgnoreCase)
            && m.EstablishmentId == establishmentId
        );

        if (existing is not null && existing.Active)
        {
            var now = clock.GetUtcNow();
            existing.Deactivate();
            await repository.UpdateModuleAsync(existing, ct);

            await repository.AddAuditEntryAsync(
                new(Guid.NewGuid(), actorId, "Module.Revoked", "SubscriptionModule", sub.Id, $"ModuleCode={moduleCode}", now),
                ct
            );
        }
    }

    public async Task<UserAccessView> AssociateUserAsync(
        string actorId,
        Guid organizationId,
        Guid establishmentId,
        AssociateUserRequest request,
        CancellationToken ct
    )
    {
        return await repository.ExecuteInTransactionAsync(async () =>
        {
            var est = await repository.GetEstablishmentAsync(establishmentId, ct)
                ?? throw new AdminNotFoundException("Estabelecimento não encontrado.");
            if (est.OrganizationId != organizationId)
                throw new AdminConflictException("O estabelecimento não pertence à organização.");

            var sub = await repository.GetSubscriptionForUpdateAsync(organizationId, ct)
                ?? throw new AdminNotFoundException("Subscrição não encontrada.");

            var existingAccesses = await repository.ListUserAccessesByOrganizationAsync(organizationId, ct);
            var isUserAlreadyActiveInOrg = existingAccesses.Any(a => a.Active && a.UserId.Equals(request.UserId, StringComparison.OrdinalIgnoreCase));

            if (!isUserAlreadyActiveInOrg)
            {
                var activeDistinctUsers = await repository.CountDistinctActiveUsersInOrganizationAsync(organizationId, ct);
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
                return new UserAccessView(current.Id, current.OrganizationId, current.EstablishmentId, current.UserId, current.Role, current.Active, current.GrantedAt);
            }

            var access = new EstablishmentAccess(Guid.NewGuid(), organizationId, establishmentId, request.UserId, request.Role, now);
            await repository.AddUserAccessAsync(access, ct);

            await repository.AddAuditEntryAsync(
                new(Guid.NewGuid(), actorId, "UserAccess.Granted", "EstablishmentAccess", access.Id, $"UserId={access.UserId},Role={access.Role}", now),
                ct
            );

            return new UserAccessView(access.Id, access.OrganizationId, access.EstablishmentId, access.UserId, access.Role, access.Active, access.GrantedAt);
        }, ct);
    }

    public async Task RevokeUserAccessAsync(
        string actorId,
        Guid organizationId,
        Guid establishmentId,
        string userId,
        CancellationToken ct
    )
    {
        var access = await repository.GetUserAccessAsync(establishmentId, userId, ct)
            ?? throw new AdminNotFoundException("Acesso de utilizador não encontrado.");

        if (access.OrganizationId != organizationId)
            throw new AdminConflictException("O acesso não pertence à organização especificada.");

        access.Revoke();
        await repository.UpdateUserAccessAsync(access, ct);

        var now = clock.GetUtcNow();
        await repository.AddAuditEntryAsync(
            new(Guid.NewGuid(), actorId, "UserAccess.Revoked", "EstablishmentAccess", access.Id, $"UserId={userId}", now),
            ct
        );
    }
}
