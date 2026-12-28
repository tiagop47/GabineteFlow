using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/workspace")]
[Authorize(Policy = "Clinic")]
public sealed class WorkspaceController(
    IWorkspaceCatalogApplicationService service,
    ClinicContext context,
    IOrganizationModules modules
) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<WorkspaceView>> Get(CancellationToken ct)
    {
        var view = await service.GetWorkspaceAsync(context.ClinicId, ct);
        return Ok(await ApplyBookingLicenseAsync(view, ct));
    }

    [HttpPut]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<WorkspaceView>> Update(UpdateWorkspace request, CancellationToken ct)
    {
        var view = await service.UpdateWorkspaceAsync(context, request, ct);
        return Ok(await ApplyBookingLicenseAsync(view, ct));
    }

    private async Task<WorkspaceView> ApplyBookingLicenseAsync(WorkspaceView view, CancellationToken ct)
    {
        var tenant = HttpContext.Features.Get<EstablishmentExecutionContext>();
        if (
            view.PublicBookingSlug is not null
            && (
                tenant?.OrganizationId is not Guid organizationId
                || !await modules.HasModuleAsync(organizationId, OnlineBookingModule.Code, ct)
            )
        )
            view = view with { PublicBookingSlug = null };
        return view;
    }
}
