using GabineteFlow.Api.Establishments;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Communications;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/communications")]
[Authorize(Policy = "Clinic")]
[RequireModule("Communications")]
public sealed class CommunicationsController(
    ICommunicationsService communications,
    IMessageTemplateService templates,
    ICommunicationSettingsService settings,
    ClinicContext context
) : ControllerBase
{
    // Which events send automatically, through which channels and with which templates (all off until saved).
    [HttpGet("settings")]
    public async Task<IActionResult> GetSettings(CancellationToken ct) =>
        Ok(await settings.GetAsync(context.ClinicId, ct));

    [HttpPut("settings")]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("communications")]
    [Authorize(Policy = "Admin")]
    public async Task<IActionResult> SaveSettings(
        [FromBody] SaveCommunicationSettings request,
        CancellationToken ct
    ) => Ok(await settings.SaveAsync(context.ClinicId, context.ActorId, request, ct));

    // Message templates live in the database; the page only edits them.
    [HttpGet("templates")]
    public async Task<IActionResult> GetTemplates(CancellationToken ct) =>
        Ok(await templates.ListAsync(context.ClinicId, ct));

    [HttpPost("templates")]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("communications")]
    [Authorize(Policy = "Admin")]
    public async Task<IActionResult> CreateTemplate(
        [FromBody] SaveMessageTemplate request,
        CancellationToken ct
    ) => StatusCode(201, await templates.CreateAsync(context.ClinicId, context.ActorId, request, ct));

    [HttpPut("templates/{id:guid}")]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("communications")]
    [Authorize(Policy = "Admin")]
    public async Task<IActionResult> UpdateTemplate(
        Guid id,
        [FromBody] SaveMessageTemplate request,
        CancellationToken ct
    ) => Ok(await templates.UpdateAsync(context.ClinicId, context.ActorId, id, request, ct));

    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary(CancellationToken ct) =>
        Ok(await communications.GetSummaryAsync(context.ClinicId, ct));

    [HttpGet("logs")]
    public async Task<IActionResult> GetLogs(CancellationToken ct) =>
        Ok(await communications.GetLogsAsync(context.ClinicId, ct));
}
