using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/cash-register")]
[Authorize(Policy = "Clinic")]
public sealed class CashRegisterController(IClinicApplicationService service, ClinicContext context)
    : ControllerBase
{
    [HttpPost("movements")]
    public async Task<ActionResult<CashMovementView>> AddMovement(
        [FromBody] CreateCashMovement request,
        CancellationToken ct
    )
    {
        var result = await service.AddCashMovementAsync(context, request, ct);
        return Created($"/api/cash-register/movements/{result.Id}", result);
    }

    [HttpGet("summary")]
    public async Task<ActionResult<CashRegisterSummary>> GetSummary(
        [FromQuery] string? date,
        CancellationToken ct
    ) => Ok(await service.GetDailyCashRegisterAsync(context.ClinicId, date, ct));

    [HttpGet("reconciliation")]
    public async Task<ActionResult<CashReconciliationReport>> GetReconciliation(
        [FromQuery] string? date,
        CancellationToken ct
    ) => Ok(await service.GetCashReconciliationAsync(context.ClinicId, date, ct));
}
