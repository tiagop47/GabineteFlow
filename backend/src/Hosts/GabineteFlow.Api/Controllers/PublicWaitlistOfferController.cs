using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/public/waitlist-offers/{token}")]
[AllowAnonymous]
[EnableRateLimiting("public-waitlist-offer")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PublicWaitlistOfferController(IPublicWaitlistOfferService service) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PublicWaitlistOfferView>> Get(string token, CancellationToken ct)
    {
        return Ok(await service.GetAsync(token, ct));
    }

    [HttpPost("claim")]
    public async Task<ActionResult<PublicWaitlistOfferActionResponse>> Claim(
        string token,
        CancellationToken ct
    )
    {
        return Result(await service.ClaimAsync(token, Request.Headers["Idempotency-Key"].ToString(), ct));
    }

    [HttpPost("decline")]
    public async Task<ActionResult<PublicWaitlistOfferActionResponse>> Decline(
        string token,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] DeclineWaitlistOfferRequest? request,
        CancellationToken ct
    )
    {
        return Result(
            await service.DeclineAsync(
                token,
                request?.RemoveFromWaitlist ?? false,
                Request.Headers["Idempotency-Key"].ToString(),
                ct
            )
        );
    }

    private OkObjectResult Result(PublicWaitlistOfferActionResult result)
    {
        Response.Headers["Idempotency-Replayed"] = result.IdempotencyReplayed ? "true" : "false";
        return Ok(result.Response);
    }
}
