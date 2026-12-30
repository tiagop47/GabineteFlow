using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/public/appointments/confirm/{token}")]
[AllowAnonymous]
[EnableRateLimiting("public-appointment-confirmation")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PublicAppointmentConfirmationController(IPublicAppointmentConfirmationService service)
    : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PublicAppointmentConfirmationView>> Get(string token, CancellationToken ct)
    {
        return Ok(await service.GetAsync(token, ct));
    }

    [HttpPost("confirm")]
    public async Task<ActionResult<PublicAppointmentConfirmationActionResponse>> Confirm(
        string token,
        CancellationToken ct
    )
    {
        return Result(await service.ConfirmAsync(token, Request.Headers["Idempotency-Key"].ToString(), ct));
    }

    [HttpPost("request-reschedule")]
    public async Task<ActionResult<PublicAppointmentConfirmationActionResponse>> RequestReschedule(
        string token,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RequestAppointmentRescheduleRequest? request,
        CancellationToken ct
    )
    {
        return Result(
            await service.RequestRescheduleAsync(
                token,
                request?.Note,
                Request.Headers["Idempotency-Key"].ToString(),
                ct
            )
        );
    }

    private OkObjectResult Result(PublicAppointmentConfirmationActionResult result)
    {
        Response.Headers["Idempotency-Replayed"] = result.IdempotencyReplayed ? "true" : "false";
        return Ok(result.Response);
    }
}
