using System.Net.Mail;
using System.Security.Claims;
using System.Security.Cryptography;
using GabineteFlow.Api.PatientPortal;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Communications;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/patient-portal/session")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PatientPortalSessionController(
    IPatientPortalIdentity identity,
    PublicBookingApplicationService booking,
    IPatientPortalLinkDelivery delivery,
    IConfiguration configuration
) : ControllerBase
{
    public sealed record LinkRequest(string? Email);

    public sealed record RedeemRequest(string? Token);

    [HttpPost("{slug}/link")]
    [AllowAnonymous]
    [EnableRateLimiting("patient-portal-link")]
    public async Task<IActionResult> RequestLink(string slug, LinkRequest request, CancellationToken ct)
    {
        var email = request.Email?.Trim();
        if (
            email is not { Length: > 0 and <= 254 }
            || !MailAddress.TryCreate(email, out var address)
            || !string.Equals(address.Address, email, StringComparison.Ordinal)
        )
            return BadRequest();

        var target = await booking.ResolvePublicAccessAsync(slug, ct);
        if (
            !delivery.IsReady
            || !Uri.TryCreate(configuration["PatientPortal:PublicOrigin"], UriKind.Absolute, out var origin)
            || origin.Scheme != Uri.UriSchemeHttps
            || origin.PathAndQuery != "/"
            || origin.UserInfo.Length != 0
            || origin.Fragment.Length != 0
        )
            return StatusCode(StatusCodes.Status503ServiceUnavailable);

        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var link = new UriBuilder(new Uri(origin, $"/marcar/{slug.Trim().ToLowerInvariant()}/conta"))
        {
            Fragment = $"link={token}",
        }.Uri;
        if (
            await identity.IssueLinkAsync(target.ClinicId, email, token, ct)
            && !await delivery.SendAsync(target.OrganizationId, email, link, ct)
        )
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        return Accepted();
    }

    [HttpPost("{slug}/redeem")]
    [AllowAnonymous]
    [EnableRateLimiting("patient-portal-redeem")]
    public async Task<IActionResult> Redeem(string slug, RedeemRequest request, CancellationToken ct)
    {
        if (
            request.Token is not { Length: 43 } token
            || !token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
        )
            return Unauthorized();
        var target = await booking.ResolvePublicAccessAsync(slug, ct);
        var credential = await identity.RedeemLinkAsync(target.ClinicId, token, ct);
        if (credential is null)
            return Unauthorized();
        var claims = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, credential.UserId),
                new Claim(ClaimTypes.Role, IPatientPortalIdentity.Role),
                new Claim(PatientPortalSession.Stamp, credential.SecurityStamp),
                new Claim(PatientPortalSession.Clinic, target.ClinicId.ToString()),
            ],
            PatientPortalSession.Scheme
        );
        await HttpContext.SignInAsync(PatientPortalSession.Scheme, new ClaimsPrincipal(claims));
        return NoContent();
    }

    [HttpGet("{slug}")]
    [Authorize(AuthenticationSchemes = PatientPortalSession.Scheme, Roles = IPatientPortalIdentity.Role)]
    public async Task<ActionResult<CsrfTokenView>> Session(
        string slug,
        [FromServices] IAntiforgery antiforgery,
        CancellationToken ct
    )
    {
        var target = await booking.ResolvePublicAccessAsync(slug, ct);
        if (User.FindFirstValue(PatientPortalSession.Clinic) != target.ClinicId.ToString())
            return Unauthorized();
        return Ok(new CsrfTokenView(antiforgery.GetAndStoreTokens(HttpContext).RequestToken));
    }

    [HttpPost("logout")]
    [Authorize(AuthenticationSchemes = PatientPortalSession.Scheme, Roles = IPatientPortalIdentity.Role)]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(PatientPortalSession.Scheme);
        return NoContent();
    }

    [HttpGet("{slug}/requests")]
    [Authorize(AuthenticationSchemes = PatientPortalSession.Scheme, Roles = IPatientPortalIdentity.Role)]
    [EnableRateLimiting("public-booking")]
    public async Task<ActionResult<PortalBookingRequests>> Requests(
        string slug,
        CancellationToken ct,
        [FromQuery] int page = 1
    )
    {
        if (page is < 1 or > 1_000_000)
            return BadRequest();
        var target = await booking.ResolvePublicAccessAsync(slug, ct);
        if (PortalOwner(target) is not { } ownerId)
            return Unauthorized();
        return Ok(await booking.ListPortalRequestsAsync(target, ownerId, page, ct));
    }

    [HttpPost("{slug}/requests")]
    [Authorize(AuthenticationSchemes = PatientPortalSession.Scheme, Roles = IPatientPortalIdentity.Role)]
    [EnableRateLimiting("public-booking-request")]
    public async Task<ActionResult<OnlineBookingReceipt>> SubmitRequest(
        string slug,
        OnlineBookingRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? key,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(key))
            return Problem(statusCode: 400, title: "Falta o cabeçalho Idempotency-Key.");
        var target = await booking.ResolveAsync(slug, ct);
        if (PortalOwner(target) is not { } ownerId)
            return Unauthorized();
        return StatusCode(201, await booking.RequestAsync(target, request, key, ownerId, ct));
    }

    [HttpPost("{slug}/requests/{id:guid}/proposal/accept")]
    [Authorize(AuthenticationSchemes = PatientPortalSession.Scheme, Roles = IPatientPortalIdentity.Role)]
    [EnableRateLimiting("patient-portal-redeem")]
    public async Task<ActionResult<PortalBookingRequest>> AcceptProposal(
        string slug,
        Guid id,
        [FromBody] RespondToBookingProposal request,
        CancellationToken ct
    )
    {
        if (request.ProposalVersion < 1)
            return BadRequest();
        var target = await booking.ResolveAsync(slug, ct);
        if (PortalOwner(target) is not { } ownerId)
            return Unauthorized();
        return Ok(await booking.AcceptProposalAsync(target, ownerId, id, request.ProposalVersion, ct));
    }

    [HttpPost("{slug}/requests/{id:guid}/proposal/decline")]
    [Authorize(AuthenticationSchemes = PatientPortalSession.Scheme, Roles = IPatientPortalIdentity.Role)]
    [EnableRateLimiting("patient-portal-redeem")]
    public async Task<ActionResult<PortalBookingRequest>> DeclineProposal(
        string slug,
        Guid id,
        [FromBody] RespondToBookingProposal request,
        CancellationToken ct
    )
    {
        if (request.ProposalVersion < 1)
            return BadRequest();
        var target = await booking.ResolvePublicAccessAsync(slug, ct);
        if (PortalOwner(target) is not { } ownerId)
            return Unauthorized();
        return Ok(await booking.DeclineProposalAsync(target, ownerId, id, request.ProposalVersion, ct));
    }

    private string? PortalOwner(PublicBookingTarget target) =>
        User.FindFirstValue(PatientPortalSession.Clinic) == target.ClinicId.ToString()
            ? User.FindFirstValue(ClaimTypes.NameIdentifier)
            : null;
}
