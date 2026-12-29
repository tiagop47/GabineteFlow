using System.Security.Claims;
using GabineteFlow.Api.PatientPortal;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/patient-portal/session")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PatientPortalSessionController(
    PatientPortalMagicLinkService magicLinks,
    PublicBookingApplicationService booking,
    PatientPortalPacksService packs
) : ControllerBase
{
    [HttpPost("{slug}/link")]
    [AllowAnonymous]
    [EnableRateLimiting("patient-portal-link")]
    public async Task<IActionResult> RequestLink(string slug, LinkRequest request, CancellationToken ct)
    {
        var target = await booking.ResolvePublicAccessAsync(slug, ct);
        return await magicLinks.RequestLinkAsync(
            target,
            slug,
            request.Email,
            request.BookingResume,
            ct
        ) switch
        {
            PortalLinkRequestOutcome.InvalidInput => BadRequest(),
            PortalLinkRequestOutcome.Unavailable => StatusCode(StatusCodes.Status503ServiceUnavailable),
            _ => Accepted(),
        };
    }

    [HttpPost("{slug}/redeem")]
    [AllowAnonymous]
    [EnableRateLimiting("patient-portal-redeem")]
    public async Task<IActionResult> Redeem(string slug, RedeemRequest request, CancellationToken ct)
    {
        var target = await booking.ResolvePublicAccessAsync(slug, ct);
        var principal = await magicLinks.RedeemAsync(target, request.Token, ct);
        if (principal is null)
        {
            return Unauthorized();
        }

        await HttpContext.SignInAsync(PatientPortalSession.Scheme, principal);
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
        {
            return Unauthorized();
        }

        var ownerId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var own = ownerId is null ? null : await booking.GetPortalOwnContactAsync(target, ownerId, ct);
        var email = User.FindFirstValue(PatientPortalSession.VerifiedEmail);
        var contact = new PatientPortalContactView(own?.Name, own?.Phone, email);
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
        {
            return BadRequest();
        }

        var target = await booking.ResolvePublicAccessAsync(slug, ct);
        if (PortalOwner(target) is not { } ownerId)
        {
            return Unauthorized();
        }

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
        {
            return Problem(statusCode: 400, title: "Falta o cabeçalho Idempotency-Key.");
        }

        var target = await booking.ResolveAsync(slug, ct);
        if (PortalOwner(target) is not { } ownerId)
        {
            return Unauthorized();
        }

        var receipt = await booking.RequestAsync(target, request, key, ownerId, ct);
        return StatusCode(201, receipt);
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
        {
            return Unauthorized();
        }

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
        {
            return Unauthorized();
        }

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
        {
            return Unauthorized();
        }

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
        {
            return Unauthorized();
        }

        // Sessions minted before the mailbox claim existed fail closed: without the verified
        // email there is no proof the account may read the bound patient's packs.
        if (string.IsNullOrWhiteSpace(User.FindFirstValue(PatientPortalSession.VerifiedEmail)))
        {
            return Unauthorized();
        }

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
        {
            return BadRequest();
        }

        var target = await booking.ResolveAsync(slug, ct);
        if (PortalOwner(target) is not { } ownerId)
        {
            return Unauthorized();
        }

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
        {
            return BadRequest();
        }

        var target = await booking.ResolvePublicAccessAsync(slug, ct);
        if (PortalOwner(target) is not { } ownerId)
        {
            return Unauthorized();
        }

        return Ok(await booking.DeclineProposalAsync(target, ownerId, id, request.ProposalVersion, ct));
    }

    private string? PortalOwner(PublicBookingTarget target)
    {
        return User.FindFirstValue(PatientPortalSession.Clinic) == target.ClinicId.ToString()
            ? User.FindFirstValue(ClaimTypes.NameIdentifier)
            : null;
    }

    public sealed record LinkRequest(string? Email, string? BookingResume = null);

    public sealed record RedeemRequest(string? Token);
}
