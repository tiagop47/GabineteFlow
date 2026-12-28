namespace GabineteFlow.Admin.Core.Dtos;

public sealed record IntegrationEstablishmentView(Guid IntegrationId, Guid EstablishmentId, string Name);

public sealed record EstablishmentOwnerView(Guid Id, Guid OrganizationId);
