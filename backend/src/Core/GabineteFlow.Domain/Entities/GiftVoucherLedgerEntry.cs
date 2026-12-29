using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

/// <summary>
///     Immutable movement of a gift voucher balance. Entries are never updated or deleted:
///     <see cref="ApplicationDbContext" /> rejects both in <c>ProtectHistory</c>.
/// </summary>
public sealed class GiftVoucherLedgerEntry : ClinicEntity, IImmutableRecord
{
    public const int MaxIdempotencyKeyLength = 64;
    public const int MaxReferenceLength = 120;

    private GiftVoucherLedgerEntry() { }

    private GiftVoucherLedgerEntry(
        Guid clinicId,
        Guid voucherId,
        GiftVoucherLedgerKind kind,
        decimal delta,
        decimal balanceAfter,
        string? idempotencyKey,
        string actorId,
        DateTimeOffset occurredAtUtc,
        string? reference = null
    )
        : base(clinicId)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new DomainException("Tipo de movimento de vale inválido.");
        }

        if (delta == 0)
        {
            throw new DomainException("O movimento tem de alterar o saldo do vale.");
        }

        if (balanceAfter < 0)
        {
            throw new DomainException("O saldo do vale não pode ser negativo.");
        }

        VoucherId = Rules.Identifier(voucherId, "Vale");
        Kind = kind;
        Delta = delta;
        BalanceAfter = balanceAfter;
        IdempotencyKey =
            kind == GiftVoucherLedgerKind.Void && idempotencyKey is null
                ? null
                : Rules.Text(idempotencyKey, MaxIdempotencyKeyLength, "Idempotency-Key");
        Reference = Rules.PlainText(reference, MaxReferenceLength, "Referência");
        ActorId = Rules.Text(actorId, 450, "Utilizador");
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
    }

    public Guid VoucherId { get; private set; }
    public GiftVoucherLedgerKind Kind { get; private set; }
    public decimal Delta { get; private set; }
    public decimal BalanceAfter { get; private set; }
    public string? IdempotencyKey { get; private set; }
    public string? Reference { get; private set; }
    public string ActorId { get; private set; } = "";
    public DateTimeOffset OccurredAtUtc { get; private set; }

    string IImmutableRecord.ImmutabilityViolationMessage =>
        "O extrato de vales é imutável: não pode ser alterado nem eliminado.";

    public static GiftVoucherLedgerEntry Issue(
        Guid clinicId,
        Guid voucherId,
        decimal amount,
        string idempotencyKey,
        string actorId,
        DateTimeOffset at
    )
    {
        return new GiftVoucherLedgerEntry(
            clinicId,
            voucherId,
            GiftVoucherLedgerKind.Issue,
            amount,
            amount,
            idempotencyKey,
            actorId,
            at
        );
    }

    public static GiftVoucherLedgerEntry Redeem(
        Guid clinicId,
        Guid voucherId,
        decimal amount,
        decimal balanceAfter,
        string idempotencyKey,
        string actorId,
        DateTimeOffset at,
        string? reference = null
    )
    {
        return new GiftVoucherLedgerEntry(
            clinicId,
            voucherId,
            GiftVoucherLedgerKind.Redeem,
            -amount,
            balanceAfter,
            idempotencyKey,
            actorId,
            at,
            reference
        );
    }

    public static GiftVoucherLedgerEntry Void(
        Guid clinicId,
        Guid voucherId,
        decimal previousRemaining,
        string actorId,
        DateTimeOffset at
    )
    {
        return new GiftVoucherLedgerEntry(
            clinicId,
            voucherId,
            GiftVoucherLedgerKind.Void,
            -previousRemaining,
            0,
            idempotencyKey: null,
            actorId,
            at,
            reference: null
        );
    }
}
