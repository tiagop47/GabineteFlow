using GabineteFlow.Admin.Core.Safety;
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
    ClinicContext context
) : ControllerBase
{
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
        return Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Envios desativados",
            detail: ExternalCommunicationSafety.DisabledMessage,
            extensions: new Dictionary<string, object?> { ["code"] = ExternalCommunicationSafety.DisabledCode });
    }
}
