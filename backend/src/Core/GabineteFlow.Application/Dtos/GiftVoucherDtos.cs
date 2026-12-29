using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Dtos;

public sealed record GiftVoucherLedgerEntryView(
    Guid Id,
    GiftVoucherLedgerKind Kind,
    decimal Delta,
    decimal BalanceAfter,
    string? Reference,
    string ActorId,
    DateTimeOffset OccurredAtUtc
);

public sealed record GiftVoucherView(
    Guid Id,
    string Code,
    decimal InitialAmount,
    decimal RemainingAmount,
    PaymentMethod PaymentMethod,
    string Status,
    string? RecipientName,
    string? BuyerName,
    string? Notes,
    Guid? PatientId,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset? ExpiresAtUtc,
    DateTimeOffset? VoidedAtUtc,
    string? VoidReason,
    int Version,
    IReadOnlyList<GiftVoucherLedgerEntryView> Entries
);

public sealed record IssueGiftVoucherRequest(
    decimal Amount,
    PaymentMethod PaymentMethod,
    string? RecipientName = null,
    string? BuyerName = null,
    string? Notes = null,
    int? ValidityDays = null,
    Guid? PatientId = null
);

public sealed record IssuedGiftVoucher(GiftVoucherView Voucher, bool Replayed);

public sealed record RedeemGiftVoucherRequest(decimal Amount, int Version, string? Reference = null);

public sealed record RedeemedGiftVoucher(GiftVoucherView Voucher, bool Replayed);

public sealed record VoidGiftVoucherRequest(string Reason, int Version);
