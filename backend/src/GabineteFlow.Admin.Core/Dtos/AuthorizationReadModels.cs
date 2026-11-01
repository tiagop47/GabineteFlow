using GabineteFlow.Admin.Domain.Enums;

namespace GabineteFlow.Admin.Core.Dtos;

public sealed record AuthorizationOrganization(Guid Id, OrganizationStatus Status);

public sealed record AuthorizedEstablishment(Guid Id, EstablishmentRole Role, bool IsLeader);

public sealed record AuthorizationSubscription(
    Guid Id,
    SubscriptionStatus Status,
    DateTimeOffset StartsAt,
    DateTimeOffset CurrentPeriodEnd,
    int GracePeriodDays
);
