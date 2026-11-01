using GabineteFlow.Api.Establishments;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Infrastructure.Repositories;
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
public sealed class SmartSchedulingController(SmartSchedulingService service, ClinicContext context)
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
        return StatusCode(201, new CreatedResourceView(entry.Id, entry.Version));
    }

    [HttpGet("vacancies")]
    public async Task<ActionResult<IReadOnlyList<VacancyView>>> Vacancies(CancellationToken ct) =>
        Ok(await service.VacanciesAsync(context.ClinicId, ct));

    [HttpGet("vacancies/{id:guid}/suggestions")]
    public async Task<ActionResult<IReadOnlyList<WaitlistSuggestion>>> Suggestions(
        Guid id,
        CancellationToken ct
    )
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await service.SuggestionsAsync(context.ClinicId, id, ct));
    }

    [HttpPost("waitlist/{id:guid}/approve")]
    public async Task<ActionResult<AppointmentView>> Approve(
        Guid id,
        ApproveWaitlistSuggestion request,
        CancellationToken ct
    ) => StatusCode(201, (await service.ApproveAsync(context, id, request, ct)).Appointment);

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

    public sealed record CancelWaitlistEntry(int Version);
}
