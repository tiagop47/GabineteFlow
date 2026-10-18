using GabineteFlow.Api.Team;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/agenda/team")]
[Authorize(Policy = "Clinic")]
public sealed class TeamAgendaController(ITeamAgendaReader reader, ClinicContext context) : ControllerBase
{
    [HttpGet]
    [EmployeeAccess(EmployeeOperation.Read)]
    public async Task<IActionResult> Read(
        [FromQuery] string from,
        [FromQuery] string to,
        CancellationToken ct
    )
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(
            await reader.ReadAsync(
                context.ClinicId,
                AppointmentApplication.ParseInstant(from),
                AppointmentApplication.ParseInstant(to),
                ct
            )
        );
    }
}
