using GabineteFlow.Api.Establishments;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/reports")]
[Authorize(Policy = "Clinic")]
[RequireModule("Reports")]
public sealed class ReportsController(
    IReportsApplicationService reports,
    ICashRegisterApplicationService cashRegister,
    ClinicContext context
) : ControllerBase
{
    [HttpGet("activity")]
    public async Task<ActionResult<ActivityReport>> GetActivity(
        [FromQuery] string from,
        [FromQuery] string to,
        CancellationToken ct
    )
    {
        return Ok(await reports.GetActivityReportAsync(context.ClinicId, from, to, ct));
    }

    /// <summary>
    ///     Resumo do dia para o líder (receita por origem, sessões e valores por cliente).
    ///     Só Admin; os totais usam a mesma base do resumo de caixa do dia.
    /// </summary>
    [HttpGet("daily-summary")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<DailySummaryReport>> GetDailySummary(
        [FromQuery] string? date,
        CancellationToken ct
    )
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await reports.GetDailySummaryAsync(context.ClinicId, date, ct));
    }

    [HttpPost("blind-close")]
    public async Task<ActionResult<BlindCashCloseResult>> BlindClose(
        [FromBody] BlindCashCloseRequest request,
        CancellationToken ct
    )
    {
        return Ok(await cashRegister.PerformBlindCashCloseAsync(context, request, ct));
    }
}
