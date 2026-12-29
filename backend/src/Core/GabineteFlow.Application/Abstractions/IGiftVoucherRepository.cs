using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

/// <summary>Gift vouchers: issue, partial redemption and void, all clinic-scoped and cash-register aware.</summary>
public interface IGiftVoucherRepository
{
    Task<IReadOnlyList<GiftVoucherView>> ListAsync(
        Guid clinicId,
        string? query,
        string? status,
        CancellationToken ct
    );

    Task<GiftVoucherView> GetByCodeAsync(Guid clinicId, string code, CancellationToken ct);

    /// <summary>
    ///     Issues a voucher and records the cash inflow in one transaction. The Idempotency-Key replays the
    ///     stored voucher for the same request and conflicts for any other use.
    /// </summary>
    Task<IssuedGiftVoucher> IssueAsync(
        ClinicContext context,
        IssueGiftVoucherRequest request,
        string? idempotencyKey,
        CancellationToken ct
    );

    /// <summary>
    ///     Redeems part of a voucher balance. No cash movement is written: the money entered the register
    ///     at issue time, so redemption never counts twice. The Idempotency-Key replays the stored entry.
    /// </summary>
    Task<RedeemedGiftVoucher> RedeemAsync(
        ClinicContext context,
        Guid id,
        RedeemGiftVoucherRequest request,
        string? idempotencyKey,
        CancellationToken ct
    );

    /// <summary>Voids an untouched voucher and refunds its full amount to the cash register.</summary>
    Task<GiftVoucherView> VoidAsync(
        ClinicContext context,
        Guid id,
        VoidGiftVoucherRequest request,
        CancellationToken ct
    );
}
