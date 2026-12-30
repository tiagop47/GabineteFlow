using System.Security.Cryptography;
using System.Text;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

/// <summary>
///     Gift voucher (vale / cartão de oferta) sold at the till. The remaining balance only ever moves
///     through ledger entries; the voucher itself is never deleted.
/// </summary>
public sealed class GiftVoucher : ClinicEntity
{
    public const int MaxCodeLength = 24;
    public const int MaxNameLength = 120;
    public const int MaxNotesLength = 500;
    public const int MaxVoidReasonLength = 300;
    public const int MaxIdempotencyKeyLength = 64;
    public const decimal MaxAmount = 10000.00m;

    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    private GiftVoucher() { }

    public GiftVoucher(
        Guid clinicId,
        decimal initialAmount,
        PaymentMethod paymentMethod,
        string issuedBy,
        DateTimeOffset issuedAtUtc,
        string idempotencyKey,
        string? recipientName = null,
        string? buyerName = null,
        string? notes = null,
        Guid? patientId = null,
        DateTimeOffset? expiresAtUtc = null
    )
        : base(clinicId)
    {
        if (
            initialAmount <= 0
            || initialAmount > MaxAmount
            || decimal.Round(initialAmount, 2) != initialAmount
        )
        {
            throw new DomainException(
                "Indique um valor de vale entre 0,01 e 10 000,00, com até duas casas decimais."
            );
        }

        if (!Enum.IsDefined(paymentMethod))
        {
            throw new DomainException("Método de pagamento inválido.");
        }

        Code = GenerateCode();
        InitialAmount = initialAmount;
        RemainingAmount = initialAmount;
        PaymentMethod = paymentMethod;
        RecipientName = Rules.PlainText(recipientName, MaxNameLength, "Nome do destinatário");
        BuyerName = Rules.PlainText(buyerName, MaxNameLength, "Nome do comprador");
        Notes = Rules.PlainText(notes, MaxNotesLength, "Notas", multiline: true);
        PatientId = patientId is { } patient ? Rules.Identifier(patient, "Cliente") : null;
        IssuedBy = Rules.Text(issuedBy, 450, "Utilizador");
        IssuedAtUtc = issuedAtUtc.ToUniversalTime();
        ExpiresAtUtc = expiresAtUtc?.ToUniversalTime();
        IdempotencyKey = Rules.Text(idempotencyKey, MaxIdempotencyKeyLength, "Idempotency-Key");
    }

    public string Code { get; private set; } = "";
    public decimal InitialAmount { get; private set; }
    public decimal RemainingAmount { get; private set; }
    public PaymentMethod PaymentMethod { get; private set; }
    public string? RecipientName { get; private set; }
    public string? BuyerName { get; private set; }
    public string? Notes { get; private set; }
    public Guid? PatientId { get; private set; }
    public string IssuedBy { get; private set; } = "";
    public DateTimeOffset IssuedAtUtc { get; private set; }
    public DateTimeOffset? ExpiresAtUtc { get; private set; }
    public DateTimeOffset? VoidedAtUtc { get; private set; }
    public string? VoidedBy { get; private set; }
    public string? VoidReason { get; private set; }
    public string IdempotencyKey { get; private set; } = "";
    public int Version { get; private set; } = 1;

    /// <summary>Human-readable state at an instant; the order is voided, redeemed, expired, active.</summary>
    public string StatusAt(DateTimeOffset now)
    {
        var at = now.ToUniversalTime();
        if (VoidedAtUtc.HasValue)
        {
            return "Voided";
        }

        if (RemainingAmount == 0)
        {
            return "Redeemed";
        }

        if (ExpiresAtUtc is { } expiry && expiry <= at)
        {
            return "Expired";
        }

        return "Active";
    }

    public void Redeem(decimal amount, DateTimeOffset now)
    {
        if (VoidedAtUtc is not null)
        {
            throw new ConflictException("Não é possível resgatar um vale anulado.");
        }

        var at = now.ToUniversalTime();
        if (ExpiresAtUtc is { } expiry && expiry <= at)
        {
            throw new ConflictException("O vale expirou e já não pode ser resgatado.");
        }

        if (amount <= 0)
        {
            throw new DomainException("O valor a resgatar tem de ser superior a zero.");
        }

        if (decimal.Round(amount, 2) != amount)
        {
            throw new DomainException("Indique um valor com no máximo 2 casas decimais.");
        }

        if (amount > RemainingAmount)
        {
            throw new ConflictException("O valor a resgatar ultrapassa o saldo disponível do vale.");
        }

        RemainingAmount = decimal.Round(RemainingAmount - amount, 2);
        Version++;
    }

    public void Void(string actor, string reason, DateTimeOffset now)
    {
        if (VoidedAtUtc is not null)
        {
            throw new ConflictException("Este vale já foi anulado.");
        }

        if (RemainingAmount != InitialAmount)
        {
            throw new ConflictException("Não é possível anular um vale que já teve resgates.");
        }

        var at = now.ToUniversalTime();
        if (ExpiresAtUtc.HasValue && ExpiresAtUtc.Value <= at)
        {
            throw new ConflictException("Não é possível anular um vale expirado.");
        }

        var voidedBy = Rules.Text(actor, 450, "Utilizador");
        var voidReason = Rules.Text(reason, MaxVoidReasonLength, "Motivo");

        VoidedAtUtc = at;
        VoidedBy = voidedBy;
        VoidReason = voidReason;
        RemainingAmount = 0;
        Version++;
    }

    /// <summary>Cryptographically random <c>VALE-XXXX-XXXX</c> code over an unambiguous alphabet.</summary>
    public static string GenerateCode()
    {
        var builder = new StringBuilder("VALE-", 14);
        for (var i = 0; i < 8; i++)
        {
            if (i == 4)
            {
                builder.Append('-');
            }

            builder.Append(CodeAlphabet[RandomNumberGenerator.GetInt32(CodeAlphabet.Length)]);
        }

        return builder.ToString();
    }
}
