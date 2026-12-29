using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/session-packs")]
[Authorize(Policy = "Clinic")]
public sealed class SessionPacksController(SessionPacksApplicationService packs, ClinicContext context)
    : ControllerBase
{
    [HttpGet("templates")]
    [Authorize(Roles = "Admin,Reception")]
    public async Task<ActionResult<IReadOnlyList<SessionPackTemplateView>>> Templates(CancellationToken ct)
    {
        return Ok(await packs.ListTemplatesAsync(context.ClinicId, ct));
    }

    [HttpPost("templates")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<SessionPackTemplateView>> CreateTemplate(
        SaveSessionPackTemplate request,
        CancellationToken ct
    )
    {
        var result = await packs.AddTemplateAsync(context, request, ct);
        return Created($"/api/session-packs/templates/{result.Id}", result);
    }

    [HttpPut("templates/{id:guid}")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<SessionPackTemplateView>> UpdateTemplate(
        Guid id,
        UpdateSessionPackTemplate request,
        CancellationToken ct
    )
    {
        return Ok(await packs.UpdateTemplateAsync(context, id, request, ct));
    }

    [HttpGet("patients/{patientId:guid}")]
    [Authorize(Roles = "Admin,Reception")]
    public async Task<ActionResult<IReadOnlyList<PatientSessionPackView>>> PatientPacks(
        Guid patientId,
        CancellationToken ct
    )
    {
        return Ok(await packs.ListPatientPacksAsync(context.ClinicId, patientId, ct));
    }

    [HttpPost("{id:guid}/adjust")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<PatientSessionPackView>> Adjust(
        Guid id,
        AdjustSessionPack request,
        CancellationToken ct
    )
    {
        return Ok(await packs.AdjustPackAsync(context, id, request, ct));
    }
}
