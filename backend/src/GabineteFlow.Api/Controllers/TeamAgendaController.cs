using GabineteFlow.Api.Team;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Scheduling;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/agenda/team")]
[Authorize(Policy = "Clinic")]
public sealed class TeamAgendaController(
    ITeamAgendaReader reader,
    IBilledTeamAgendaFilter billed,
    ClinicContext context
) : ControllerBase
{
    [HttpGet]
    [EmployeeAccess(EmployeeOperation.ReadTeamAgenda)]
    public async Task<ActionResult<TeamAgenda>> Read(
        [FromQuery] string from,
        [FromQuery] string to,
        CancellationToken ct
    )
    {
        Response.Headers.CacheControl = "no-store";
        var agenda = await reader.ReadAsync(
            context.ClinicId,
            AppointmentApplication.ParseInstant(from),
            AppointmentApplication.ParseInstant(to),
            ct
        );
        return Ok(await billed.ApplyAsync(context.ClinicId, agenda, ct));
    }
}
