using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/cash-register")]
[Authorize(Policy = "Clinic")]
public sealed class CashRegisterController(ICashRegisterApplicationService service, ClinicContext context)
    : ControllerBase
{
    [HttpPost("movements")]
    public async Task<ActionResult<CashMovementView>> AddMovement(
        [FromBody] CreateCashMovement request,
        [FromHeader(Name = "Idempotency-Key")] string? key,
        CancellationToken ct
    )
    {
        var result = await service.AddCashMovementAsync(context, request, key, ct);
        if (key is not null)
        {
            Response.Headers["Idempotency-Replayed"] = result.Replayed.ToString().ToLowerInvariant();
        }

        return result.Replayed
            ? Ok(result.Movement)
            : Created($"/api/cash-register/movements/{result.Movement.Id}", result.Movement);
    }

    [HttpGet("summary")]
    public async Task<ActionResult<CashRegisterSummary>> GetSummary(
        [FromQuery] string? date,
        CancellationToken ct
    )
    {
        return Ok(await service.GetDailyCashRegisterAsync(context.ClinicId, date, ct));
    }

    [HttpGet("reconciliation")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<CashReconciliationReport>> GetReconciliation(
        [FromQuery] string? date,
        CancellationToken ct
    )
    {
        return Ok(await service.GetCashReconciliationAsync(context.ClinicId, date, ct));
    }
}
