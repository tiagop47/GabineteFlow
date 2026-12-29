using GabineteFlow.Api.Establishments;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Communications;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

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
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<CommunicationSettingsView>> GetSettings(CancellationToken ct)
    {
        return Ok(await settings.GetAsync(context.ClinicId, ct));
    }

    [HttpPut("settings")]
    [EnableRateLimiting("communications")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<CommunicationSettingsView>> SaveSettings(
        [FromBody] SaveCommunicationSettings request,
        CancellationToken ct
    )
    {
        return Ok(await settings.SaveAsync(context.ClinicId, context.ActorId, request, ct));
    }

    // Message templates live in the database; the page only edits them.
    [HttpGet("templates")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<IReadOnlyList<MessageTemplateView>>> GetTemplates(CancellationToken ct)
    {
        return Ok(await templates.ListAsync(context.ClinicId, ct));
    }

    [HttpPost("templates")]
    [EnableRateLimiting("communications")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<MessageTemplateView>> CreateTemplate(
        [FromBody] SaveMessageTemplate request,
        [FromHeader(Name = "Idempotency-Key")] Guid? requestId,
        CancellationToken ct
    )
    {
        return StatusCode(
            201,
            await templates.CreateAsync(context.ClinicId, context.ActorId, request, requestId, ct)
        );
    }

    [HttpPut("templates/{id:guid}")]
    [EnableRateLimiting("communications")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<MessageTemplateView>> UpdateTemplate(
        Guid id,
        [FromBody] SaveMessageTemplate request,
        CancellationToken ct
    )
    {
        return Ok(await templates.UpdateAsync(context.ClinicId, context.ActorId, id, request, ct));
    }

    [HttpGet("summary")]
    [Authorize(Roles = "Admin,Reception")]
    public async Task<ActionResult<CommunicationsSummaryDto>> GetSummary(CancellationToken ct)
    {
        return Ok(await communications.GetSummaryAsync(context.ClinicId, ct));
    }

    [HttpGet("sms-balance")]
    [Authorize(Roles = "Admin,Reception")]
    public async Task<ActionResult<SmsBalanceView>> GetSmsBalance(CancellationToken ct)
    {
        return Ok(await communications.GetSmsBalanceAsync(context.ClinicId, ct));
    }

    [HttpPost("sms-balance/refresh")]
    [EnableRateLimiting("communications")]
    [Authorize(Roles = "Admin,Reception")]
    public async Task<ActionResult<SmsBalanceView>> RefreshSmsBalance(CancellationToken ct)
    {
        return Ok(await communications.RefreshSmsBalanceAsync(context.ClinicId, ct));
    }

    [HttpGet("health")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<CommunicationsHealthDto>> GetHealth(CancellationToken ct)
    {
        return Ok(await communications.GetHealthAsync(context.ClinicId, ct));
    }

    [HttpGet("logs")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<IReadOnlyList<CommunicationLogDto>>> GetLogs(CancellationToken ct)
    {
        return Ok(await communications.GetLogsAsync(context.ClinicId, ct));
    }
}
