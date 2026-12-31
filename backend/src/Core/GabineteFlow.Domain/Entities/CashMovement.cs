using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

public sealed class CashMovement : ClinicEntity
{
    public const int MaxIdempotencyKeyLength = 64;

    private CashMovement() { }

    private CashMovement(Guid clinicId)
        : base(clinicId) { }

    public Guid? AppointmentId { get; private set; }
    public Guid? PatientId { get; private set; }
    public Guid? SaleId { get; private set; }
    public Guid? GiftVoucherId { get; private set; }
    public CashMovementType Type { get; private set; }
    public FiscalChannel FiscalChannel { get; private set; }
    public PaymentMethod Method { get; private set; }
    public decimal Amount { get; private set; }
    public string Description { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
    public DateOnly? CashDate { get; private set; }
    public string CreatedBy { get; private set; } = "";
    public string? IdempotencyKey { get; private set; }

    public static CashMovement Create(
        Guid clinicId,
        CashMovementType type,
        PaymentMethod method,
        decimal amount,
        string description,
        string createdBy,
        DateTimeOffset createdAt,
        Guid? appointmentId = null,
        Guid? patientId = null,
        Guid? saleId = null,
        Guid? giftVoucherId = null,
        string? idempotencyKey = null,
        DateOnly? cashDate = null
    )
    {
        Rules.Identifier(clinicId, "Gabinete");
        if (!Enum.IsDefined(type) || !Enum.IsDefined(method))
        {
            throw new DomainException("Tipo de movimento ou método de pagamento inválido.");
        }

        if (amount <= 0 || amount > 999999.99m || decimal.Round(amount, 2) != amount)
        {
            throw new DomainException(
                "O valor do movimento deve ser superior a zero e até duas casas decimais."
            );
        }

        var desc = Rules.Text(description, 250, "Descrição");
        var user = Rules.Text(createdBy, 100, "Utilizador");
        var key = idempotencyKey is null
            ? null
            : Rules.Text(idempotencyKey, MaxIdempotencyKeyLength, "Idempotency-Key");

        return new CashMovement(clinicId)
        {
            Type = type,
            Method = method,
            Amount = amount,
            Description = desc,
            CreatedBy = user,
            CreatedAt = createdAt.ToUniversalTime(),
            CashDate = cashDate,
            AppointmentId = appointmentId,
            PatientId = patientId,
            SaleId = saleId,
            GiftVoucherId = giftVoucherId,
            IdempotencyKey = key,
        };
    }

    public void AssignCashDate(DateOnly date)
    {
        CashDate = date;
    }

    public void AssignFiscalChannel(FiscalChannel channel)
    {
        FiscalChannel = channel;
    }
}
