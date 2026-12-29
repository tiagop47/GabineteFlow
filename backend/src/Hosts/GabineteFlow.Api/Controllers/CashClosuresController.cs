using GabineteFlow.Api.Establishments;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

/// <summary>Reads a saved blind close and reopens it; closing itself is POST /api/reports/blind-close.</summary>
[ApiController]
[Route("api/reports/blind-close")]
[Authorize(Policy = "Clinic")]
[RequireModule("Reports")]
public sealed class CashClosuresController(ICashRegisterApplicationService service, ClinicContext context)
    : ControllerBase
{
    [HttpGet("{date}")]
    public async Task<ActionResult<BlindCashCloseResult>> Get(string date, CancellationToken ct)
    {
        return await service.GetCashClosureAsync(context.ClinicId, date, ct) is { } closure
            ? Ok(closure)
            : NoContent();
    }

    [HttpPost("{date}/reopen")]
    [Authorize(Policy = "Admin")]
    public async Task<IActionResult> Reopen(
        string date,
        [FromBody] ReopenCashClosure request,
        CancellationToken ct
    )
    {
        await service.ReopenCashClosureAsync(context, date, request, ct);
        return NoContent();
    }
}
