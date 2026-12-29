using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Caching.Memory;

namespace GabineteFlow.Api.Controllers;

/// <summary>
///     Anonymous booking page of one clinic. The public address is the only input that selects a tenant:
///     it is resolved with system access, then every query runs inside that organization (fail-closed otherwise).
///     Unknown, disabled and unlicensed addresses all answer 404, so addresses cannot be probed.
/// </summary>
[ApiController]
[Route("api/public/booking/{slug}")]
[AllowAnonymous]
[EnableRateLimiting("public-booking")]
public sealed class PublicBookingController(PublicBookingApplicationService booking, IMemoryCache cache)
    : ControllerBase
{
    private static readonly TimeSpan EquipmentAvailabilityCacheLifetime = TimeSpan.FromSeconds(60);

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

    [HttpGet("~/api/public/home")]
    public async Task<ActionResult<PublicCompanyHomePage>> CompanyHome(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await booking.GetCompanyHomeAsync(ct));
    }

    /// <summary>
    ///     Store chooser of the installation (/lojas): only published pages of active establishments.
    ///     Lives outside the {slug} route so a clinic literally named "stores" keeps its own address.
    /// </summary>
    [HttpGet("~/api/public/stores")]
    public async Task<ActionResult<PublicStoreList>> Stores(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await booking.GetStoresAsync(ct));
    }

    /// <summary>
    ///     Cover image of the public homepage; follows the same publication rule as /home
    ///     (PagePublished ?? Enabled), revalidated inside the image query.
    /// </summary>
    [HttpGet("cover")]
    public async Task<IActionResult> Cover(string slug, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(await booking.GetCoverAsync(slug, ct), "image/png");
    }

    [HttpGet("privacy")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<PublicBookingPrivacy>> Privacy(string slug, CancellationToken ct)
    {
        return Ok(await booking.GetPrivacyAsync(slug, ct));
    }

    /// <summary>Estimated next free start within 7 days per published machine; cached 60s per clinic, no personal data.</summary>
    [HttpGet("equipment-availability")]
    public async Task<ActionResult<IReadOnlyList<PublicEquipmentAvailability>>> EquipmentAvailability(
        string slug,
        CancellationToken ct
    )
    {
        Response.Headers.CacheControl = "no-store";
        var target = await booking.ResolveAsync(slug, ct);
        var cacheKey = $"public-equipment-availability:{target.ClinicId:N}";
        if (
            cache.TryGetValue(cacheKey, out IReadOnlyList<PublicEquipmentAvailability>? cached)
            && cached is not null
        )
        {
            return Ok(cached);
        }

        var availability = await booking.GetEquipmentAvailabilityAsync(target, ct);
        cache.Set(
            cacheKey,
            availability,
            new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = EquipmentAvailabilityCacheLifetime,
                Size = 1,
            }
        );
        return Ok(availability);
    }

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
}
