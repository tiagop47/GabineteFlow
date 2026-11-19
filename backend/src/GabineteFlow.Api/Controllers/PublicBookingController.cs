using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GabineteFlow.Api.Controllers;

/// <summary>Anonymous booking page of one clinic. The public address is the only input that selects a tenant:
/// it is resolved with system access, then every query runs inside that organization (fail-closed otherwise).
/// Unknown, disabled and unlicensed addresses all answer 404, so addresses cannot be probed.</summary>
[ApiController]
[Route("api/public/booking/{slug}")]
[AllowAnonymous]
[EnableRateLimiting("public-booking")]
public sealed class PublicBookingController(PublicBookingApplicationService booking) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PublicBookingPage>> Page(string slug, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await booking.GetPageAsync(slug, ct));
    }

    /// <summary>Public homepage of the same address; hidden sections are already removed by the server.</summary>
    [HttpGet("home")]
    public async Task<ActionResult<PublicHomePage>> Home(string slug, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await booking.GetHomeAsync(slug, ct));
    }

    [HttpGet("privacy")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<PublicBookingPrivacy>> Privacy(string slug, CancellationToken ct) =>
        Ok(await booking.GetPrivacyAsync(slug, ct));

    [HttpGet("slots")]
    public async Task<ActionResult<IReadOnlyList<PublicSlot>>> Slots(
        string slug,
        [FromQuery] Guid serviceId,
        [FromQuery] Guid? practitionerId,
        [FromQuery] string date,
        CancellationToken ct
    )
    {
        return Ok(await booking.GetSlotsAsync(slug, serviceId, practitionerId, date, ct));
    }

    [HttpPost("requests")]
    [EnableRateLimiting("public-booking-request")]
    public async Task<ActionResult<OnlineBookingReceipt>> Submit(
        string slug,
        [FromBody] OnlineBookingRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? key,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(key))
            return Problem(statusCode: 400, title: "Falta o cabeçalho Idempotency-Key.");
        Response.Headers.CacheControl = "no-store";
        return StatusCode(201, await booking.RequestAsync(slug, request, key, ct));
    }
}
