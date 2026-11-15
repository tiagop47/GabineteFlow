using GabineteFlow.Api.Establishments;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/online-booking/practitioners/{practitionerId:guid}/photo")]
[Authorize(Policy = "Admin")]
[RequireModule(OnlineBookingModule.Code)]
public sealed class OnlineBookingPhotosController(OnlineBookingPhotoService photos, ClinicContext context)
    : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<OnlineBookingPhotoView>> Get(Guid practitionerId, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await photos.GetAsync(context.ClinicId, practitionerId, ct));
    }

    [HttpPut]
    public async Task<ActionResult<OnlineBookingPhotoView>> Save(
        Guid practitionerId,
        [FromBody] SaveOnlineBookingPhoto request,
        CancellationToken ct
    )
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await photos.SaveAsync(context, practitionerId, request, ct));
    }
}

[ApiController]
[Route("api/public/booking/{slug}/images/{practitionerId:guid}")]
[AllowAnonymous]
[EnableRateLimiting("public-booking")]
public sealed class PublicBookingPhotosController(PublicBookingApplicationService booking) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(string slug, Guid practitionerId, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(await booking.GetPhotoAsync(slug, practitionerId, ct), "image/png");
    }
}
