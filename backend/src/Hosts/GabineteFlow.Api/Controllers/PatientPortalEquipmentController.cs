using System.Security.Claims;
using GabineteFlow.Api.PatientPortal;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/public/patient-portal/{slug}/equipment")]
[Authorize(AuthenticationSchemes = PatientPortalSession.Scheme, Roles = IPatientPortalIdentity.Role)]
[EnableRateLimiting("public-booking")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PatientPortalEquipmentController(
    PublicBookingApplicationService booking,
    PatientPortalEquipmentService service
) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PatientPortalEquipmentResponse>> List(string slug, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var target = await booking.ResolveActivePublicAccessAsync(slug, ct);
        var ownerId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var verifiedEmail = User.FindFirstValue(PatientPortalSession.VerifiedEmail);
        if (
            User.FindFirstValue(PatientPortalSession.Clinic) != target.ClinicId.ToString()
            || string.IsNullOrWhiteSpace(ownerId)
            || string.IsNullOrWhiteSpace(verifiedEmail)
        )
        {
            return Unauthorized();
        }

        return Ok(await service.ListAsync(target, ownerId, verifiedEmail, ct));
    }
}
