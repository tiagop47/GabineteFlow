using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure.Access;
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
public sealed class PublicBookingController(
    IOnlineBookingRepository repository,
    IOrganizationModules modules,
    OnlineBookingService booking,
    OrganizationDataScope scope
) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PublicBookingPage>> Page(string slug, CancellationToken ct)
    {
        var target = await Resolve(slug, ct);
        using (scope.BeginOrganization(target.OrganizationId))
            return Ok(await booking.GetPageAsync(target, ct));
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
        var target = await Resolve(slug, ct);
        using (scope.BeginOrganization(target.OrganizationId))
            return Ok(await booking.GetSlotsAsync(target, serviceId, practitionerId, date, ct));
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
        var target = await Resolve(slug, ct);
        Response.Headers.CacheControl = "no-store";
        using (scope.BeginOrganization(target.OrganizationId))
            return StatusCode(201, await booking.RequestAsync(target, request, key, ct));
    }

    private async Task<PublicBookingTarget> Resolve(string slug, CancellationToken ct)
    {
        string valid;
        try
        {
            valid = OnlineBookingSettings.ValidSlug(slug);
        }
        catch (DomainException)
        {
            throw new NotFoundException();
        }
        PublicBookingTarget? target;
        using (scope.BeginSystem())
            target = await repository.FindEnabledBySlugAsync(valid, ct);
        if (
            target is null
            || !await modules.HasModuleAsync(target.OrganizationId, OnlineBookingModule.Code, ct)
        )
            throw new NotFoundException();
        return target;
    }
}
