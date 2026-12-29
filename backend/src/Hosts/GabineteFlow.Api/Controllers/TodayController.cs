using GabineteFlow.Api.Team;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

/// <summary>
///     One read for the default "Hoje" screen. The employee filter scopes practitioners to their own
///     agenda; optional attention items are decided here from the role and licensed modules.
/// </summary>
[ApiController]
[Route("api/today")]
[Authorize(Policy = "Clinic")]
public sealed class TodayController(TodayService service, ClinicContext context) : ControllerBase
{
    [HttpGet]
    [EmployeeAccess(EmployeeOperation.Read)]
    public async Task<ActionResult<TodayView>> Get(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var tenant = HttpContext.Features.Get<EstablishmentExecutionContext>();
        if (tenant is null || tenant.EstablishmentId != context.ClinicId)
        {
            return Forbid();
        }

        return Ok(await service.GetAsync(context.ClinicId, tenant.UserRole, tenant.ActiveModules, ct));
    }
}
