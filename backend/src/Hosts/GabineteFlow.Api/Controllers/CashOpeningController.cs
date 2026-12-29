using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/cash-register/opening")]
[Authorize(Policy = "Clinic")]
public sealed class CashOpeningController(CashOpeningService service, ClinicContext context) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<CashOpeningStatus>> Get([FromQuery] DateOnly? date, CancellationToken ct)
    {
        return Ok(await service.GetStatusAsync(context.ClinicId, ct, date));
    }

    [HttpPost]
    public async Task<ActionResult<CashOpeningStatus>> Open(OpenCashRegister request, CancellationToken ct)
    {
        return Ok(await service.OpenAsync(context, request, ct));
    }
}
