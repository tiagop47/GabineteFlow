namespace GabineteFlow.Application.Dtos;

public sealed record XdEnrichment(string Status, XdCustomer? Customer, DateTimeOffset? LastVerifiedAt);
