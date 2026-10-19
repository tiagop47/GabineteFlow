using GabineteFlow.Api.Tenancy;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/communications")]
[Authorize(Policy = "Clinic")]
[RequireModule("Communications")]
public sealed class CommunicationsController(
    ICommunicationsApplicationService communications,
    IMessageTemplateRepository templates,
    ICommunicationSettingsRepository settings,
    ClinicContext context
) : ControllerBase
{
    // Which events send automatically, through which channels and with which templates (all off until saved).
    [HttpGet("settings")]
    public async Task<IActionResult> GetSettings(CancellationToken ct) =>
        Ok(await settings.GetAsync(context.ClinicId, ct));

    [HttpPut("settings")]
    [Authorize(Policy = "Admin")]
    public async Task<IActionResult> SaveSettings([FromBody] SaveCommunicationSettings request, CancellationToken ct) =>
        Ok(await settings.SaveAsync(context, request, ct));

    // Message templates live in the database; the page only edits them.
    [HttpGet("templates")]
    public async Task<IActionResult> GetTemplates(CancellationToken ct) =>
        Ok(await templates.ListAsync(context.ClinicId, ct));

    [HttpPost("templates")]
    [Authorize(Policy = "Admin")]
    public async Task<IActionResult> CreateTemplate(
        [FromBody] SaveMessageTemplate request,
        CancellationToken ct
    ) => StatusCode(201, await templates.CreateAsync(context, request, ct));

    [HttpPut("templates/{id:guid}")]
    [Authorize(Policy = "Admin")]
    public async Task<IActionResult> UpdateTemplate(
        Guid id,
        [FromBody] SaveMessageTemplate request,
        CancellationToken ct
    ) => Ok(await templates.UpdateAsync(context, id, request, ct));

    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary(CancellationToken ct) =>
        Ok(await communications.GetSummaryAsync(context.ClinicId, ct));

    [HttpGet("logs")]
    public async Task<IActionResult> GetLogs(CancellationToken ct) =>
        Ok(await communications.GetLogsAsync(context.ClinicId, ct));

    [HttpGet("campaigns")]
    public async Task<IActionResult> GetCampaigns(CancellationToken ct) =>
        Ok(await communications.GetCampaignsAsync(context.ClinicId, ct));

    [HttpPost("send-test")]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("communications")]
    [Authorize(Policy = "Admin")]
    public IActionResult SendTest([FromBody] SendTestMessageRequest request)
    {
        return Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Envios desativados",
            detail: CommunicationDeliveryPolicy.DisabledMessage,
            extensions: new Dictionary<string, object?>
            {
                ["code"] = CommunicationDeliveryPolicy.DisabledCode,
            }
        );
    }
}
