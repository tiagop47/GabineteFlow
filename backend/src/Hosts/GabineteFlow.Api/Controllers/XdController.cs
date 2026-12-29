using GabineteFlow.Api.Establishments;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/integrations/xd")]
[Authorize(Policy = "Clinic")]
[RequireModule("XdSync")]
public sealed class XdController(IXdCustomerApplicationService service, ClinicContext context)
    : ControllerBase
{
    [HttpGet("capabilities")]
    public ActionResult<XdCapabilities> Capabilities()
    {
        return Ok(service.GetXdCapabilities());
    }

    [HttpGet("customers")]
    public async Task<ActionResult<IReadOnlyList<XdCustomer>>> Search(
        [FromQuery] string query,
        [FromQuery] int? afterId,
        CancellationToken ct
    )
    {
        return Ok(await service.SearchXdCustomersAsync(query, afterId, ct));
    }

    [HttpGet("employees")]
    public async Task<ActionResult<IReadOnlyList<XdEmployee>>> Employees(CancellationToken ct)
    {
        return Ok(await service.GetXdEmployeesAsync(ct));
    }

    [HttpPost("sync")]
    public async Task<ActionResult<XdSyncResult>> Sync(ConfirmXdSync request, CancellationToken ct)
    {
        return Ok(await service.SyncAllXdCustomersAsync(context, ct, request.PlanToken));
    }

    [HttpGet("sync/preview")]
    public async Task<ActionResult<XdSyncPreview>> Preview(CancellationToken ct)
    {
        return Ok(await service.PreviewXdSyncAsync(context, ct));
    }

    [HttpGet("patients-not-in-xd")]
    public async Task<ActionResult<PagedResult<PatientView>>> PatientsNotInXd(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        CancellationToken ct = default
    )
    {
        return Ok(await service.PatientsNotInXdAsync(context, page, pageSize, ct));
    }

    [HttpGet("contact-issues")]
    public async Task<ActionResult<IReadOnlyList<XdContactIssueView>>> ContactIssues(CancellationToken ct)
    {
        return Ok(await service.XdContactIssuesAsync(context.ClinicId, ct));
    }

    [HttpPost("contact-issues/{id:guid}/resolve")]
    public async Task<IActionResult> ResolveContactIssue(
        Guid id,
        ResolveXdContactIssue request,
        CancellationToken ct
    )
    {
        await service.ResolveXdContactIssueAsync(context, id, request.UseXd, request.Version, ct);
        return NoContent();
    }
}
