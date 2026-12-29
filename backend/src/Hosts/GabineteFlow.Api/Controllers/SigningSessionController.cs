using GabineteFlow.Api.Signing;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Signing;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using IAuthenticationService = GabineteFlow.Application.Abstractions.IAuthenticationService;

namespace GabineteFlow.Api.Controllers;

/// <summary>
///     Tablet signing mode. Only the isolated <see cref="SigningSession" /> cookie authorizes these actions;
///     the service revalidates request, workspace, module and patient on every call.
/// </summary>
[ApiController]
[Route("api/signing/session")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Authorize(AuthenticationSchemes = SigningSession.Scheme)]
[EnableRateLimiting("signing-session")]
public sealed class SigningSessionController(ISigningSessionService signing) : ControllerBase
{
    // Token bound to the signing identity, available whatever the request state (the PIN exit of an
    // expired or cancelled session still needs it).
    [HttpGet("csrf")]
    public ActionResult<CsrfTokenView> Csrf([FromServices] IAntiforgery antiforgery)
    {
        _ = Claims();
        return Ok(new CsrfTokenView(antiforgery.GetAndStoreTokens(HttpContext).RequestToken));
    }

    [HttpGet]
    public async Task<ActionResult<SigningSessionView>> Get(
        [FromServices] IAntiforgery antiforgery,
        CancellationToken ct
    )
    {
        return Ok(
            await signing.GetSessionAsync(
                Claims(),
                antiforgery.GetAndStoreTokens(HttpContext).RequestToken!,
                ct
            )
        );
    }

    // Exit options for the PIN dialog: answers even when the request already expired or was cancelled.
    [HttpGet("exit-options")]
    public async Task<ActionResult<SigningSessionExitOptions>> ExitOptions(CancellationToken ct)
    {
        return Ok(await signing.GetExitOptionsAsync(Claims(), ct));
    }

    [HttpPost("preview")]
    public async Task<ActionResult<SigningPreview>> Preview(
        SigningPreviewRequest request,
        CancellationToken ct
    )
    {
        return Ok(await signing.PreviewAsync(Claims(), request, ct));
    }

    [HttpPost("sign")]
    public async Task<ActionResult<SigningReceipt>> Sign(SignDocumentRequest request, CancellationToken ct)
    {
        var (receipt, created) = await signing.SignAsync(Claims(), request, ct);
        return created ? StatusCode(StatusCodes.Status201Created, receipt) : Ok(receipt);
    }

    [HttpGet("copy")]
    public async Task<ActionResult<SignedDocumentCopy>> Copy(CancellationToken ct)
    {
        return Ok(await signing.GetSessionCopyAsync(Claims(), ct));
    }

    // Ends the signing mode only; it never authenticates the team API.
    [HttpPost("unlock")]
    [EnableRateLimiting("signing-unlock")]
    public async Task<IActionResult> Unlock(SigningUnlockRequest request, CancellationToken ct)
    {
        await signing.UnlockAsync(Claims(), request, ct);
        await HttpContext.SignOutAsync(SigningSession.Scheme);
        return NoContent();
    }

    // Emergency escape when no PIN is available: ends signing mode and signs out the team session too.
    [HttpPost("abandon")]
    [EnableRateLimiting("signing-unlock")]
    public async Task<IActionResult> Abandon([FromServices] IAuthenticationService auth, CancellationToken ct)
    {
        await signing.AbandonAsync(Claims(), ct);
        await HttpContext.SignOutAsync(SigningSession.Scheme);
        await auth.LogoutAsync();
        return NoContent();
    }

    private SigningSessionClaims Claims()
    {
        return SigningSession.Claims(User) ?? throw new SigningSessionException(401, "SigningSessionInvalid");
    }
}
