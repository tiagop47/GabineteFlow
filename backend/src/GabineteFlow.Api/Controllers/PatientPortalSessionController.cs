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
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/patient-portal/session")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PatientPortalSessionController(
    IPatientPortalIdentity identity,
    PublicBookingApplicationService booking,
    PatientPortalPacksService packs,
    IPatientPortalLinkDelivery delivery,
    IConfiguration configuration
) : ControllerBase
{
    public sealed record LinkRequest(string? Email, string? BookingResume = null);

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
        var resume = request.BookingResume;
        if (
            !string.IsNullOrEmpty(resume)
            && (resume.Length > 320 || !resume.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        )
            return BadRequest();

        var target = await booking.ResolvePublicAccessAsync(slug, ct);
        if (
            !delivery.IsReady(target.OrganizationId)
            || !Uri.TryCreate(configuration["PatientPortal:PublicOrigin"], UriKind.Absolute, out var origin)
            || origin.Scheme != Uri.UriSchemeHttps
            || origin.PathAndQuery != "/"
            || origin.UserInfo.Length != 0
            || origin.Fragment.Length != 0
        )
            return StatusCode(StatusCodes.Status503ServiceUnavailable);

        var hashKey = configuration["Communications:RecipientHashKey"];
        if (string.IsNullOrWhiteSpace(hashKey) || hashKey.Length < 32)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);

        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var fragment = $"link={token}";
        if (!string.IsNullOrEmpty(resume))
            fragment += $"&resume={resume}";
        var link = new UriBuilder(new Uri(origin, $"/marcar/{slug.Trim().ToLowerInvariant()}/conta"))
        {
            Fragment = fragment,
        }.Uri;
        if (
            await identity.IssueLinkAsync(target.ClinicId, email, token, ct)
            && !await delivery.SendAsync(target.OrganizationId, email, link, ct, target.ClinicName)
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
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, credential.UserId),
            new(ClaimTypes.Role, IPatientPortalIdentity.Role),
            new(PatientPortalSession.Stamp, credential.SecurityStamp),
            new(PatientPortalSession.Clinic, target.ClinicId.ToString()),
        };
        // The redeemed mailbox stays inside the protected cookie, separate from the generated username.
        if (!string.IsNullOrEmpty(credential.VerifiedEmail))
            claims.Add(new(PatientPortalSession.VerifiedEmail, credential.VerifiedEmail));
        await HttpContext.SignInAsync(
            PatientPortalSession.Scheme,
            new ClaimsPrincipal(new ClaimsIdentity(claims, PatientPortalSession.Scheme))
        );
        return NoContent();
    }

    [HttpGet("{slug}")]
    [Authorize(AuthenticationSchemes = PatientPortalSession.Scheme, Roles = IPatientPortalIdentity.Role)]
    public async Task<ActionResult<PatientPortalSessionView>> Session(
        string slug,
        [FromServices] IAntiforgery antiforgery,
        CancellationToken ct
    )
    {
        var target = await booking.ResolvePublicAccessAsync(slug, ct);
        if (User.FindFirstValue(PatientPortalSession.Clinic) != target.ClinicId.ToString())
            return Unauthorized();
        var ownerId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var pending = ownerId is null ? null : await booking.GetPortalOwnContactAsync(target, ownerId, ct);
        var name = pending?.Name ?? User.FindFirstValue(PatientPortalSession.OwnName);
        var phone = pending?.Phone ?? User.FindFirstValue(PatientPortalSession.OwnPhone);
        var email = User.FindFirstValue(PatientPortalSession.VerifiedEmail);
        var contact = new PatientPortalContactView(name, phone, email);
        return Ok(
            new PatientPortalSessionView(antiforgery.GetAndStoreTokens(HttpContext).RequestToken, contact)
        );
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
    [HttpPost("/api/public/booking/{slug}/requests")]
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
        var receipt = await booking.RequestAsync(target, request, key, ownerId, ct);
        await RememberContactInCookieAsync(request.Name, request.Phone);
        return StatusCode(201, receipt);
    }

    private async Task RememberContactInCookieAsync(string? name, string? phone)
    {
        var trimmedName = name?.Trim();
        var trimmedPhone = phone?.Trim();
        if (string.IsNullOrEmpty(trimmedName) && string.IsNullOrEmpty(trimmedPhone))
            return;
        var auth = await HttpContext.AuthenticateAsync(PatientPortalSession.Scheme);
        var claims = User
            .Claims.Where(c => c.Type is not (PatientPortalSession.OwnName or PatientPortalSession.OwnPhone))
            .ToList();
        if (!string.IsNullOrEmpty(trimmedName))
            claims.Add(
                new(PatientPortalSession.OwnName, trimmedName.Length > 100 ? trimmedName[..100] : trimmedName)
            );
        if (!string.IsNullOrEmpty(trimmedPhone))
            claims.Add(
                new(
                    PatientPortalSession.OwnPhone,
                    trimmedPhone.Length > 30 ? trimmedPhone[..30] : trimmedPhone
                )
            );
        var props = auth.Properties is not null
            ? new AuthenticationProperties
            {
                IssuedUtc = auth.Properties.IssuedUtc,
                ExpiresUtc = auth.Properties.ExpiresUtc,
                IsPersistent = auth.Properties.IsPersistent,
            }
            : null;
        await HttpContext.SignInAsync(
            PatientPortalSession.Scheme,
            new ClaimsPrincipal(new ClaimsIdentity(claims, PatientPortalSession.Scheme)),
            props
        );
    }

    [HttpGet("{slug}/requests/{appointmentId:guid}/pre-intake")]
    [Authorize(AuthenticationSchemes = PatientPortalSession.Scheme, Roles = IPatientPortalIdentity.Role)]
    [EnableRateLimiting("patient-portal-pre-intake")]
    public async Task<ActionResult<PortalPreIntakeView>> GetPreIntake(
        string slug,
        Guid appointmentId,
        CancellationToken ct
    )
    {
        var target = await booking.ResolvePortalAccessAsync(slug, ct);
        if (PortalOwner(target) is not { } ownerId)
            return Unauthorized();
        var view = await booking.GetPortalPreIntakeAsync(target, ownerId, appointmentId, ct);
        return view is null ? NoContent() : Ok(view);
    }

    [HttpPut("{slug}/requests/{appointmentId:guid}/pre-intake")]
    [Authorize(AuthenticationSchemes = PatientPortalSession.Scheme, Roles = IPatientPortalIdentity.Role)]
    [EnableRateLimiting("patient-portal-pre-intake")]
    public async Task<ActionResult<PortalPreIntakeView>> SavePreIntake(
        string slug,
        Guid appointmentId,
        SavePortalPreIntakeRequest request,
        CancellationToken ct
    )
    {
        var target = await booking.ResolvePortalAccessAsync(slug, ct);
        if (PortalOwner(target) is not { } ownerId)
            return Unauthorized();
        return Ok(await booking.SavePortalPreIntakeAsync(target, ownerId, appointmentId, request, ct));
    }

    [HttpPost("{slug}/requests/{appointmentId:guid}/pre-intake/revoke")]
    [Authorize(AuthenticationSchemes = PatientPortalSession.Scheme, Roles = IPatientPortalIdentity.Role)]
    [EnableRateLimiting("patient-portal-pre-intake")]
    public async Task<ActionResult<PortalPreIntakeView>> RevokePreIntake(
        string slug,
        Guid appointmentId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RevokePortalPreIntakeRequest? request,
        CancellationToken ct
    )
    {
        var target = await booking.ResolvePortalAccessAsync(slug, ct);
        if (PortalOwner(target) is not { } ownerId)
            return Unauthorized();
        return Ok(
            await booking.RevokePortalPreIntakeAsync(target, ownerId, appointmentId, request?.Version, ct)
        );
    }

    [HttpGet("/api/public/patient-portal/{slug}/packs")]
    [Authorize(AuthenticationSchemes = PatientPortalSession.Scheme, Roles = IPatientPortalIdentity.Role)]
    [EnableRateLimiting("public-booking")]
    public async Task<ActionResult<IReadOnlyList<PortalSessionPackView>>> Packs(
        string slug,
        CancellationToken ct
    )
    {
        var target = await booking.ResolvePublicAccessAsync(slug, ct);
        if (PortalOwner(target) is not { } ownerId)
            return Unauthorized();
        // Sessions minted before the mailbox claim existed fail closed: without the verified
        // email there is no proof the account may read the bound patient's packs.
        if (string.IsNullOrWhiteSpace(User.FindFirstValue(PatientPortalSession.VerifiedEmail)))
            return Unauthorized();
        return Ok(
            await packs.ListAsync(
                target,
                ownerId,
                User.FindFirstValue(PatientPortalSession.VerifiedEmail)!,
                ct
            )
        );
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
