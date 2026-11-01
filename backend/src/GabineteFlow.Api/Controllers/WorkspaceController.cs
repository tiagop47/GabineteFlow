using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/workspace")]
[Authorize(Policy = "Clinic")]
public sealed class WorkspaceController(IClinicApplicationService service, ClinicContext context)
    : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<WorkspaceView>> Get(CancellationToken ct) =>
        Ok(await service.GetWorkspaceAsync(context.ClinicId, ct));

    [HttpPut]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<WorkspaceView>> Update(UpdateWorkspace request, CancellationToken ct) =>
        Ok(await service.UpdateWorkspaceAsync(context, request, ct));
}
