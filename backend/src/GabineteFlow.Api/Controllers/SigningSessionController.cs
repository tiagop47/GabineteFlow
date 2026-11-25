using GabineteFlow.Api.Signing;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Signing;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GabineteFlow.Api.Controllers;

/// <summary>Tablet signing mode. Only the isolated <see cref="SigningSession"/> cookie authorizes these actions;
/// the service revalidates request, workspace, module and patient on every call.</summary>
[ApiController]
[Route("api/signing/session")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Authorize(AuthenticationSchemes = SigningSession.Scheme)]
[EnableRateLimiting("signing-session")]
public sealed class SigningSessionController(IDocumentSigningService signing) : ControllerBase
{
    // The one-use secret travels in the body only; the CSRF token comes from /api/auth/csrf.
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

    [HttpGet]
    public async Task<ActionResult<SigningSessionView>> Get(
        [FromServices] IAntiforgery antiforgery,
        CancellationToken ct
    ) =>
        Ok(
            await signing.GetSessionAsync(
                Claims(),
                antiforgery.GetAndStoreTokens(HttpContext).RequestToken!,
                ct
            )
        );

    [HttpPost("preview")]
    public async Task<ActionResult<SigningPreview>> Preview(
        SigningPreviewRequest request,
        CancellationToken ct
    ) => Ok(await signing.PreviewAsync(Claims(), request, ct));

    [HttpPost("sign")]
    public async Task<ActionResult<SigningReceipt>> Sign(SignDocumentRequest request, CancellationToken ct)
    {
        var (receipt, created) = await signing.SignAsync(Claims(), request, ct);
        return created ? StatusCode(StatusCodes.Status201Created, receipt) : Ok(receipt);
    }

    [HttpGet("copy")]
    public async Task<ActionResult<SignedDocumentCopy>> Copy(CancellationToken ct) =>
        Ok(await signing.GetSessionCopyAsync(Claims(), ct));

    // Ends the signing mode only; it never authenticates the team API.
    [HttpPost("unlock")]
    [EnableRateLimiting("signing-unlock")]
    public async Task<IActionResult> Unlock(SigningUnlockRequest request, CancellationToken ct)
    {
        await signing.UnlockAsync(Claims(), request, ct);
        await HttpContext.SignOutAsync(SigningSession.Scheme);
        return NoContent();
    }

    private SigningSessionClaims Claims() =>
        SigningSession.Claims(User) ?? throw new SigningSessionException(401, "SigningSessionInvalid");
}
