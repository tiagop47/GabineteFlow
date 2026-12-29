using GabineteFlow.Api.Team;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/availability/slots")]
[Authorize(Policy = "Clinic")]
public sealed class SlotsController(ISlotApplicationService slots, ClinicContext context) : ControllerBase
{
    [HttpGet]
    [EmployeeAccess(EmployeeOperation.ReadOwnAvailability)]
    public async Task<ActionResult<SlotSearchResult>> Search(
        Guid practitionerId,
        Guid serviceId,
        string from,
        string to,
        CancellationToken ct,
        int stepMinutes = 15
    )
    {
        return Ok(
            await slots.SearchAsync(context.ClinicId, practitionerId, serviceId, from, to, stepMinutes, ct)
        );
    }
}
