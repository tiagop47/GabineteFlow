using GabineteFlow.Api.Signing;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GabineteFlow.Api.Controllers;

/// <summary>Opens the tablet signing mode. Kept apart from <see cref="SigningSessionController"/> on purpose:
/// that controller authenticates only the SigningSession scheme, which would replace the caller identity with an
/// anonymous one and break the CSRF token of /api/auth/csrf, bound to the team user on the same tablet.</summary>
[ApiController]
[Route("api/signing/session")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class SigningSessionOpenController(IDocumentSigningService signing) : ControllerBase
{
    // The one-use secret travels in the body only.
    [HttpPost("open")]
    [AllowAnonymous]
    [EnableRateLimiting("signing-open")]
    public async Task<IActionResult> Open(OpenSigningSession request, CancellationToken ct)
    {
        var ticket = await signing.OpenSessionAsync(request, ct);
        await HttpContext.SignInAsync(
            SigningSession.Scheme,
            SigningSession.Principal(ticket),
            new AuthenticationProperties
            {
                IsPersistent = false,
                AllowRefresh = false,
                ExpiresUtc = ticket.CookieExpiresAtUtc,
            }
        );
        return NoContent();
    }
}
