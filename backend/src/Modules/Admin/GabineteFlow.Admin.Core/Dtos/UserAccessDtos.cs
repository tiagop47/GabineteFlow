using GabineteFlow.Admin.Domain.Enums;

namespace GabineteFlow.Admin.Core.Dtos;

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
