using GabineteFlow.Api.Establishments;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/reports")]
[Authorize(Policy = "Clinic")]
[RequireModule("Reports")]
public sealed class ReportsController(IClinicApplicationService service, ClinicContext context)
    : ControllerBase
{
    [HttpGet("activity")]
    public async Task<ActionResult<ActivityReport>> GetActivity(
        [FromQuery] string from,
        [FromQuery] string to,
        CancellationToken ct
    ) => Ok(await service.GetActivityReportAsync(context.ClinicId, from, to, ct));

    [HttpPost("blind-close")]
    public async Task<ActionResult<BlindCashCloseResult>> BlindClose(
        [FromBody] BlindCashCloseRequest request,
        CancellationToken ct
    ) => Ok(await service.PerformBlindCashCloseAsync(context, request, ct));
}
