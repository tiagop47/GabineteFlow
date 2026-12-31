using System.Text.Json.Serialization;
using GabineteFlow.Api.Establishments;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Scheduling.SmartScheduling;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/smart-scheduling")]
[Authorize(Roles = "Admin,Reception")]
[Authorize(Policy = "Clinic")]
[RequireModule(SmartSchedulingModule.Code)]
[EnableRateLimiting("smart-scheduling")]
public sealed class SmartSchedulingController(ISmartSchedulingService service, ClinicContext context)
    : ControllerBase
{
    [HttpGet("waitlist")]
    public async Task<ActionResult<PagedResult<WaitlistEntryView>>> List(
        [FromQuery] int page = 1,
        CancellationToken ct = default
    )
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await service.ListAsync(context.ClinicId, page, ct));
    }

    [HttpPost("waitlist")]
    public async Task<ActionResult<CreatedResourceView>> Add(AddWaitlistEntry request, CancellationToken ct)
    {
        var entry = await service.AddAsync(context, request, ct);
        return StatusCode(201, entry);
    }

    [HttpGet("vacancies")]
    public async Task<ActionResult<IReadOnlyList<VacancyView>>> Vacancies(CancellationToken ct)
    {
        return Ok(await service.VacanciesAsync(context.ClinicId, ct));
    }

    [HttpGet("vacancies/{id:guid}/suggestions")]
    public async Task<ActionResult<IReadOnlyList<WaitlistSuggestion>>> Suggestions(
        Guid id,
        CancellationToken ct
    )
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await service.SuggestionsAsync(context.ClinicId, id, ct));
    }

    [HttpGet("offers")]
    public async Task<ActionResult<IReadOnlyList<WaitlistOfferSummaryView>>> Offers(
        [FromQuery] Guid? vacancyId,
        CancellationToken ct
    )
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await service.ListOffersAsync(context.ClinicId, vacancyId, ct));
    }

    [HttpPost("waitlist/{id:guid}/offer")]
    public async Task<ActionResult<WaitlistOfferSummaryView>> CreateOffer(
        Guid id,
        CreateWaitlistOfferRequest request,
        CancellationToken ct
    )
    {
        Response.Headers.CacheControl = "no-store";
        return StatusCode(201, await service.CreateOfferAsync(context, id, request, ct));
    }

    [HttpPost("offers/{id:guid}/cancel")]
    public async Task<IActionResult> CancelOffer(Guid id, CancellationToken ct)
    {
        await service.CancelOfferAsync(context, id, ct);
        return NoContent();
    }

    [HttpPost("waitlist/{id:guid}/approve")]
    public async Task<ActionResult<AppointmentView>> Approve(
        Guid id,
        ApproveWaitlistSuggestion request,
        CancellationToken ct
    )
    {
        return StatusCode(201, (await service.ApproveAsync(context, id, request, ct)).Appointment);
    }

    [HttpPost("waitlist/{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(
        Guid id,
        [FromBody] CancelWaitlistEntry request,
        CancellationToken ct
    )
    {
        await service.CancelAsync(context, id, request.Version, ct);
        return NoContent();
    }

    public sealed record CancelWaitlistEntry([property: JsonRequired] int Version);
}
