namespace GabineteFlow.Application.Dtos;

public sealed record TenantEstablishmentView(
    Guid Id,
    Guid OrganizationId,
    string OrganizationName,
    string Name,
    bool Operational = true
);
