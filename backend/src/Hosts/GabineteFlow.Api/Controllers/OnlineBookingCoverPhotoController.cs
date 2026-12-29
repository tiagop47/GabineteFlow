using GabineteFlow.Api.Establishments;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

/// <summary>
///     Homepage cover image (Admin only). The image becomes public only while the page itself is
///     published; visibility is never stored on the cover.
/// </summary>
[ApiController]
[Route("api/online-booking/cover-photo")]
[Authorize(Policy = "Admin")]
[RequireModule(OnlineBookingModule.Code)]
public sealed class OnlineBookingCoverPhotoController(
    OnlineBookingCoverPhotoService cover,
    ClinicContext context
) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<OnlineBookingCoverPhotoView>> Get(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await cover.GetAsync(context.ClinicId, ct));
    }

    [HttpPut]
    public async Task<ActionResult<OnlineBookingCoverPhotoView>> Save(
        [FromBody] SaveOnlineBookingCoverPhoto request,
        CancellationToken ct
    )
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await cover.SaveAsync(context, request, ct));
    }

    [HttpDelete]
    public async Task<ActionResult<OnlineBookingCoverPhotoView>> Delete(CancellationToken ct)
    {
        // Accept only a well-formed entity-tag: "12", W/"12" or a bare 12. Unmatched quotes stay stale.
        var header = Request.Headers.IfMatch.ToString().Trim();
        var value =
            header.Length > 2 && header[0] == '"' && header[^1] == '"' ? header[1..^1]
            : header.Length > 4 && header.StartsWith("W/\"", StringComparison.Ordinal) && header[^1] == '"'
                ? header[3..^1]
            : header;
        if (!int.TryParse(value, out var version) || version < 0)
        {
            return Problem(
                statusCode: StatusCodes.Status412PreconditionFailed,
                title: "Indique a versão da imagem de capa no cabeçalho If-Match."
            );
        }

        Response.Headers.CacheControl = "no-store";
        return Ok(await cover.DeleteAsync(context, version, ct));
    }
}
