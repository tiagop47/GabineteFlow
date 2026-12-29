using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/gift-vouchers")]
[Authorize(Policy = "Clinic")]
public sealed class GiftVouchersController(GiftVoucherService vouchers, ClinicContext context)
    : ControllerBase
{
    [HttpGet]
    [Authorize(Roles = "Admin,Reception")]
    public async Task<ActionResult<IReadOnlyList<GiftVoucherView>>> List(
        [FromQuery] string? query,
        [FromQuery] string? status,
        CancellationToken ct
    )
    {
        return Ok(await vouchers.ListAsync(context.ClinicId, query, status, ct));
    }

    [HttpGet("by-code/{code}")]
    [Authorize(Roles = "Admin,Reception")]
    public async Task<ActionResult<GiftVoucherView>> ByCode(string code, CancellationToken ct)
    {
        return Ok(await vouchers.GetByCodeAsync(context.ClinicId, code, ct));
    }

    [HttpPost]
    [Authorize(Roles = "Admin,Reception")]
    public async Task<ActionResult<GiftVoucherView>> Issue(
        IssueGiftVoucherRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? key,
        CancellationToken ct
    )
    {
        var issued = await vouchers.IssueAsync(context, request, key, ct);
        Response.Headers["Idempotency-Replayed"] = issued.Replayed.ToString().ToLowerInvariant();
        return issued.Replayed
            ? Ok(issued.Voucher)
            : Created($"/api/gift-vouchers/by-code/{issued.Voucher.Code}", issued.Voucher);
    }

    [HttpPost("{id:guid}/redeem")]
    [Authorize(Roles = "Admin,Reception")]
    public async Task<ActionResult<GiftVoucherView>> Redeem(
        Guid id,
        RedeemGiftVoucherRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? key,
        CancellationToken ct
    )
    {
        var redeemed = await vouchers.RedeemAsync(context, id, request, key, ct);
        Response.Headers["Idempotency-Replayed"] = redeemed.Replayed.ToString().ToLowerInvariant();
        return Ok(redeemed.Voucher);
    }

    [HttpPost("{id:guid}/void")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<GiftVoucherView>> Void(
        Guid id,
        VoidGiftVoucherRequest request,
        CancellationToken ct
    )
    {
        return Ok(await vouchers.VoidAsync(context, id, request, ct));
    }
}
