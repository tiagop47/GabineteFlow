using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Dtos;

public sealed record SessionPackTemplateView(
    Guid Id,
    Guid ArticleId,
    string ArticleName,
    Guid? ServiceId,
    string? ServiceName,
    int SessionCount,
    int? ValidityDays,
    bool Active,
    int Version
);

public sealed record SaveSessionPackTemplate(
    Guid ArticleId,
    Guid? ServiceId = null,
    int SessionCount = 1,
    int? ValidityDays = null
);

public sealed record UpdateSessionPackTemplate(
    Guid? ServiceId,
    int SessionCount,
    int? ValidityDays,
    bool Active,
    int Version
);

public sealed record SessionPackLedgerEntryView(
    Guid Id,
    SessionPackLedgerKind Kind,
    int Delta,
    int BalanceAfter,
    Guid? AppointmentId,
    string? Reason,
    string ActorId,
    DateTimeOffset OccurredAtUtc
);

public sealed record PatientSessionPackView(
    Guid Id,
    string Name,
    Guid TemplateId,
    Guid SaleId,
    Guid? ServiceId,
    string? ServiceName,
    int GrantedSessions,
    int ConsumedSessions,
    int RemainingSessions,
    string Status,
    DateTimeOffset PurchasedAtUtc,
    DateTimeOffset? ExpiresAtUtc,
    bool LowBalance,
    int Version,
    IReadOnlyList<SessionPackLedgerEntryView> Entries
);

public sealed record AdjustSessionPack(int Delta, string Reason, int Version);

public sealed record SettleAppointmentWithPackRequest(Guid? PackId = null);

public sealed record SettleWithPackResponse(
    Guid AppointmentId,
    Guid PackId,
    string PackName,
    int RemainingSessions,
    int GrantedSessions,
    int ConsumedSessions
);
