using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/public/branding")]
[AllowAnonymous]
[EnableRateLimiting("public-booking")]
public sealed class BrandingController(IInstallationBranding branding) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<BrandingView>> Get(CancellationToken ct)
    {
        // A new name must show as soon as the application is reloaded.
        Response.Headers.CacheControl = "no-store";
        return Ok(new BrandingView(await branding.GetNameAsync(ct)));
    }
}
