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
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<CommunicationSettingsView>> GetSettings(CancellationToken ct) =>
        Ok(await settings.GetAsync(context.ClinicId, ct));

    [HttpPut("settings")]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("communications")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<CommunicationSettingsView>> SaveSettings(
        [FromBody] SaveCommunicationSettings request,
        CancellationToken ct
    ) => Ok(await settings.SaveAsync(context.ClinicId, context.ActorId, request, ct));

    // Message templates live in the database; the page only edits them.
    [HttpGet("templates")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<IReadOnlyList<MessageTemplateView>>> GetTemplates(CancellationToken ct) =>
        Ok(await templates.ListAsync(context.ClinicId, ct));

    [HttpPost("templates")]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("communications")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<MessageTemplateView>> CreateTemplate(
        [FromBody] SaveMessageTemplate request,
        [FromHeader(Name = "Idempotency-Key")] Guid? requestId,
        CancellationToken ct
    ) =>
        StatusCode(
            201,
            await templates.CreateAsync(context.ClinicId, context.ActorId, request, requestId, ct)
        );

    [HttpPut("templates/{id:guid}")]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("communications")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<MessageTemplateView>> UpdateTemplate(
        Guid id,
        [FromBody] SaveMessageTemplate request,
        CancellationToken ct
    ) => Ok(await templates.UpdateAsync(context.ClinicId, context.ActorId, id, request, ct));

    [HttpGet("summary")]
    [Authorize(Roles = "Admin,Reception")]
    public async Task<ActionResult<CommunicationsSummaryDto>> GetSummary(CancellationToken ct) =>
        Ok(await communications.GetSummaryAsync(context.ClinicId, ct));

    [HttpGet("sms-balance")]
    [Authorize(Roles = "Admin,Reception")]
    public async Task<ActionResult<SmsBalanceView>> GetSmsBalance(CancellationToken ct) =>
        Ok(await communications.GetSmsBalanceAsync(context.ClinicId, ct));

    [HttpPost("sms-balance/refresh")]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("communications")]
    [Authorize(Roles = "Admin,Reception")]
    public async Task<ActionResult<SmsBalanceView>> RefreshSmsBalance(CancellationToken ct) =>
        Ok(await communications.RefreshSmsBalanceAsync(context.ClinicId, ct));

    [HttpGet("health")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<CommunicationsHealthDto>> GetHealth(CancellationToken ct) =>
        Ok(await communications.GetHealthAsync(context.ClinicId, ct));

    [HttpGet("logs")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<IReadOnlyList<CommunicationLogDto>>> GetLogs(CancellationToken ct) =>
        Ok(await communications.GetLogsAsync(context.ClinicId, ct));
}
