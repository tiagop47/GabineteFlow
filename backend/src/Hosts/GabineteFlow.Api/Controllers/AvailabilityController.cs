using GabineteFlow.Api.Team;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Scheduling.Availability;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/practitioners/{practitionerId:guid}/availability")]
[Authorize(Policy = "Clinic")]
public sealed class AvailabilityController(
    IAvailabilityApplicationService availability,
    ClinicContext context
) : ControllerBase
{
    [HttpGet]
    [Authorize(Roles = "Admin,Practitioner")]
    [EmployeeAccess(EmployeeOperation.ReadOwnAvailability)]
    public async Task<ActionResult<AvailabilityView>> Get(Guid practitionerId, CancellationToken ct)
    {
        return Ok(await availability.GetAsync(context.ClinicId, practitionerId, ct));
    }

    [HttpPut]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<AvailabilityView>> Update(
        Guid practitionerId,
        AvailabilityDefinition definition,
        CancellationToken ct
    )
    {
        return Ok(await availability.UpdateAsync(context, practitionerId, definition, ct));
    }
}
