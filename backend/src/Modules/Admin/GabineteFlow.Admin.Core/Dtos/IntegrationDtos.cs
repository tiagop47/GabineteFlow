using GabineteFlow.Admin.Domain.Enums;

namespace GabineteFlow.Admin.Core.Dtos;

public sealed record ConfigureXdIntegrationRequest(
    string Name,
    string Host,
    int Port,
    string Database,
    string User,
    string? Password,
    int CustomerEntityType,
    bool ContactWriteEnabled = false
);

public sealed record ConfigureUSenditIntegrationRequest(
    string Name,
    string Username,
    string Password,
    string SenderName,
    string Mode,
    decimal PricePerSegmentPortugal,
    decimal PricePerSegmentInternational,
    int DailyLimitOrg,
    int DailyLimitPlatform
);

public sealed record ConfigureResendIntegrationRequest(
    string Name,
    string ApiKey,
    string FromEmail,
    string? FromName = null,
    string? ReplyTo = null,
    string? BaseUrl = null,
    string? WebhookSigningSecret = null
);

public sealed record IntegrationConnectionView(
    Guid Id,
    Guid OrganizationId,
    string OrganizationName,
    string Name,
    IntegrationProvider Provider,
    string Host,
    int Port,
    string Database,
    string User,
    int CustomerEntityType,
    string Status,
    string? LastError,
    DateTimeOffset? LastVerifiedAt,
    DateTimeOffset CreatedAt,
    IReadOnlyList<Guid> AssignedEstablishmentIds,
    IReadOnlyList<string> AssignedEstablishmentNames,
    string? ProviderDetail = null,
    bool HasResendWebhookSigningSecret = false
);

public sealed record TestIntegrationResult(
    bool Success,
    string Message,
    string? ServerVersion,
    int? UserCredits = null
);

public sealed record USenditIntegrationEditView(
    Guid IntegrationId,
    string Name,
    string Username,
    string SenderName,
    string Mode,
    decimal PricePerSegmentPortugal,
    decimal PricePerSegmentInternational,
    int DailyLimitOrg,
    int DailyLimitPlatform
);

public sealed record ResendIntegrationEditView(
    Guid IntegrationId,
    string Name,
    string FromEmail,
    string? FromName,
    string? ReplyTo,
    string? BaseUrl
);

public sealed record IntegrationsPageSnapshotView(
    OrganizationView Company,
    IReadOnlyList<EstablishmentView> Establishments,
    IReadOnlyList<Guid> OpenUnknownSmsIds,
    string UnknownSmsConfirmation,
    USenditIntegrationEditView? USendit,
    ResendIntegrationEditView? Resend
);
