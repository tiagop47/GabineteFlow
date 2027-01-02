using GabineteFlow.Admin.Domain.Enums;

namespace GabineteFlow.Admin.Core.Dtos;

public sealed record OrganizationView(
    Guid Id,
    string LegalName,
    string? TradeName,
    string? VatNumber,
    OrganizationStatus Status,
    DateTimeOffset CreatedAt
);

public sealed record CreateOrganizationRequest(
    string LegalName,
    string? TradeName,
    string? VatNumber,
    string? InitialEstablishmentName,
    string? TimeZone,
    int? MaxActiveUsers = null
);

public sealed record EstablishmentView(
    Guid Id,
    Guid OrganizationId,
    string Name,
    string TimeZone,
    bool Active,
    DateTimeOffset CreatedAt
);

public sealed record CreateEstablishmentRequest(string Name, string? TimeZone);

public sealed record SupportContactView(
    int Version,
    string? DisplayName,
    string? Phone,
    string? WhatsApp,
    string? Email,
    string? Schedule
)
{
    public bool Configured => DisplayName is not null;
}

public sealed record UpdateSupportContactRequest(
    int Version,
    string? DisplayName,
    string? Phone,
    string? WhatsApp,
    string? Email,
    string? Schedule
);

public sealed record ProvisionOrganizationRequest(
    string LegalName,
    string? TradeName,
    string? VatNumber,
    string InitialEstablishmentName,
    string TimeZone,
    bool EnableCommunicationsModule,
    string LeaderUserName
);

public sealed record ProvisionedOrganizationView(
    Guid OrganizationId,
    string DisplayName,
    string LeaderUserName,
    string TemporaryPassword
);
