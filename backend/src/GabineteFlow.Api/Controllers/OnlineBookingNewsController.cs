using GabineteFlow.Api.Establishments;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

/// <summary>Admin management of plain-text news shown on the clinic's public homepage.</summary>
[ApiController]
[Route("api/online-booking/news")]
[Authorize(Policy = "Admin")]
[RequireModule(OnlineBookingModule.Code)]
public sealed class OnlineBookingNewsController(PublicNewsService news, ClinicContext context)
    : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<PublicNewsView>>> List(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await news.ListAsync(context.ClinicId, ct));
    }

    [HttpPost]
    public async Task<ActionResult<PublicNewsView>> Create(
        [FromBody] CreatePublicNews request,
        CancellationToken ct
    )
    {
        Response.Headers.CacheControl = "no-store";
        return StatusCode(201, await news.CreateAsync(context, request, ct));
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<PublicNewsView>> Update(
        Guid id,
        [FromBody] UpdatePublicNews request,
        CancellationToken ct
    )
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await news.UpdateAsync(context, id, request, ct));
    }

    [HttpPost("{id:guid}/publish")]
    public async Task<ActionResult<PublicNewsView>> Publish(
        Guid id,
        [FromBody] ChangePublicNewsStatus request,
        CancellationToken ct
    )
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await news.PublishAsync(context, id, request, ct));
    }

    [HttpPost("{id:guid}/withdraw")]
    public async Task<ActionResult<PublicNewsView>> Withdraw(
        Guid id,
        [FromBody] ChangePublicNewsStatus request,
        CancellationToken ct
    )
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await news.WithdrawAsync(context, id, request, ct));
    }
}
