using GabineteFlow.Admin.Domain.Enums;

namespace GabineteFlow.Admin.Core.Dtos;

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

public sealed record SubscriptionSummaryView(Guid Id, SubscriptionStatus Status, string? SuspensionReason);

public sealed record OrganizationModuleSummaryView(string ModuleCode, bool Active);

public sealed record OrganizationSubscriptionItemView(
    OrganizationView Organization,
    SubscriptionSummaryView? Subscription,
    IReadOnlyList<OrganizationModuleSummaryView> Modules
);
