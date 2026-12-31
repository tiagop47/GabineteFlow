using GabineteFlow.Api.Team;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

/// <summary>Machines of the current clinic. Managed by the leader, like services and catalogue types.</summary>
[ApiController]
[Route("api/equipment")]
[Authorize(Policy = "Clinic")]
public sealed class EquipmentController(
    EquipmentService equipment,
    EquipmentUtilizationService utilization,
    EquipmentBoardService board,
    ClinicContext context
) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<IReadOnlyList<EquipmentView>>> List(CancellationToken ct)
    {
        return Ok(await equipment.ListAsync(context.ClinicId, ct));
    }

    [HttpPost]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<EquipmentView>> Create(CreateEquipment request, CancellationToken ct)
    {
        var result = await equipment.CreateAsync(context, request, ct);
        return Created($"/api/equipment/{result.Id}", result);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<EquipmentView>> Update(
        Guid id,
        UpdateEquipment request,
        CancellationToken ct
    )
    {
        return Ok(await equipment.UpdateAsync(context, id, request, ct));
    }

    [HttpGet("utilization")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<EquipmentUtilizationReport>> Utilization(
        [FromQuery] string[]? period,
        CancellationToken ct
    )
    {
        // An omitted parameter selects the default; a supplied blank or repeated value stays distinguishable.
        var value = period is not null ? string.Join(",", period) : null;
        return Ok(await utilization.GetAsync(context.ClinicId, value, ct));
    }

    /// <summary>
    ///     Live machine board for reception (patient names included, staff-only). Employees need the
    ///     team agenda permission; the billed-only variant keeps colleagues' sessions as occupation only.
    /// </summary>
    [HttpGet("board")]
    [EmployeeAccess(EmployeeOperation.ReadTeamAgenda)]
    public async Task<ActionResult<EquipmentBoard>> Board(
        [FromQuery] string? date,
        [FromQuery] Guid? equipmentId,
        CancellationToken ct
    )
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await board.GetAsync(context.ClinicId, date, equipmentId, ct));
    }
}
