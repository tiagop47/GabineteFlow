using GabineteFlow.Api.Establishments;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/online-booking/equipment/{equipmentId:guid}/photo")]
[Authorize(Policy = "Admin")]
[RequireModule(OnlineBookingModule.Code)]
public sealed class OnlineBookingEquipmentPhotosController(
    OnlineBookingPhotoService photos,
    ClinicContext context
) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<OnlineBookingPhotoView>> Get(Guid equipmentId, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await photos.GetEquipmentAsync(context.ClinicId, equipmentId, ct));
    }

    [HttpPut]
    public async Task<ActionResult<OnlineBookingPhotoView>> Save(
        Guid equipmentId,
        [FromBody] SaveOnlineBookingPhoto request,
        CancellationToken ct
    )
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await photos.SaveEquipmentAsync(context, equipmentId, request, ct));
    }
}
