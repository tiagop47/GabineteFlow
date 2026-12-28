namespace GabineteFlow.Application.Dtos;

public sealed record EstablishmentChoice(
    Guid Id,
    Guid OrganizationId,
    string OrganizationName,
    string Name,
    bool Operational = true
);
