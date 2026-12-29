using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Application.Services;

/// <summary>Gift vouchers (vales): issue at the till, partial redemption against a sale and admin void.</summary>
public sealed class GiftVoucherService(IGiftVoucherRepository vouchers)
{
    public Task<IReadOnlyList<GiftVoucherView>> ListAsync(
        Guid clinic,
        string? query,
        string? status,
        CancellationToken ct
    )
    {
        return vouchers.ListAsync(clinic, query, status, ct);
    }

    public Task<GiftVoucherView> GetByCodeAsync(Guid clinic, string code, CancellationToken ct)
    {
        return vouchers.GetByCodeAsync(clinic, code, ct);
    }

    public Task<IssuedGiftVoucher> IssueAsync(
        ClinicContext context,
        IssueGiftVoucherRequest request,
        string? idempotencyKey,
        CancellationToken ct
    )
    {
        if (
            request.Amount < 0.01m
            || request.Amount > GiftVoucher.MaxAmount
            || decimal.Round(request.Amount, 2) != request.Amount
        )
        {
            throw new DomainException(
                "Indique um valor de vale entre 0,01 e 10 000,00, com até duas casas decimais."
            );
        }

        if (!Enum.IsDefined(request.PaymentMethod))
        {
            throw new DomainException("Método de pagamento inválido.");
        }

        if (request.ValidityDays is < 1 or > 3650)
        {
            throw new DomainException("A validade do vale tem de estar entre 1 e 3650 dias.");
        }

        Rules.Text(idempotencyKey, GiftVoucher.MaxIdempotencyKeyLength, "Idempotency-Key");
        Rules.PlainText(request.RecipientName, GiftVoucher.MaxNameLength, "Nome do destinatário");
        Rules.PlainText(request.BuyerName, GiftVoucher.MaxNameLength, "Nome do comprador");
        Rules.PlainText(request.Notes, GiftVoucher.MaxNotesLength, "Notas", multiline: true);
        if (request.PatientId is { } patient)
        {
            Rules.Identifier(patient, "Cliente");
        }

        return vouchers.IssueAsync(context, request, idempotencyKey, ct);
    }

    public Task<RedeemedGiftVoucher> RedeemAsync(
        ClinicContext context,
        Guid id,
        RedeemGiftVoucherRequest request,
        string? idempotencyKey,
        CancellationToken ct
    )
    {
        if (request.Amount <= 0)
        {
            throw new DomainException("O valor a resgatar tem de ser superior a zero.");
        }

        if (decimal.Round(request.Amount, 2) != request.Amount)
        {
            throw new DomainException("Indique um valor com no máximo 2 casas decimais.");
        }

        if (request.Version < 1)
        {
            throw new DomainException("Versão inválida.");
        }

        Rules.Text(idempotencyKey, GiftVoucher.MaxIdempotencyKeyLength, "Idempotency-Key");
        Rules.PlainText(request.Reference, GiftVoucherLedgerEntry.MaxReferenceLength, "Referência");
        return vouchers.RedeemAsync(context, id, request, idempotencyKey, ct);
    }

    public Task<GiftVoucherView> VoidAsync(
        ClinicContext context,
        Guid id,
        VoidGiftVoucherRequest request,
        CancellationToken ct
    )
    {
        var reason = Rules.Text(request.Reason, GiftVoucher.MaxVoidReasonLength, "Motivo");
        if (reason.Length < 3)
        {
            throw new DomainException("Indique o motivo da anulação (mínimo 3 caracteres).");
        }

        if (request.Version < 1)
        {
            throw new DomainException("Versão inválida.");
        }

        return vouchers.VoidAsync(context, id, request, ct);
    }
}
