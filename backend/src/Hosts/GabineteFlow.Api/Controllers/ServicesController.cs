using GabineteFlow.Api.Team;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/services")]
[Authorize(Policy = "Clinic")]
public sealed class ServicesController(IWorkspaceCatalogApplicationService service, ClinicContext context)
    : ControllerBase
{
    [HttpGet("page")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<PagedResult<ServiceView>>> Page(
        [FromQuery] string? query,
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        [FromQuery] string? status = null
    )
    {
        return Ok(await service.ServicesPageAsync(context.ClinicId, query, page, pageSize, status, ct));
    }

    [HttpGet]
    [EmployeeAccess(EmployeeOperation.Read)]
    public async Task<ActionResult<IReadOnlyList<ServiceView>>> List(CancellationToken ct)
    {
        return Ok(await service.ListServicesAsync(context.ClinicId, ct));
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<ServiceView>> Update(Guid id, UpdateService request, CancellationToken ct)
    {
        return Ok(await service.UpdateServiceAsync(context, id, request, ct));
    }

    [HttpPut("{id:guid}/active")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<ServiceView>> SetActive(
        Guid id,
        ChangeActive request,
        CancellationToken ct
    )
    {
        return Ok(await service.SetServiceActiveAsync(context, id, request, ct));
    }

    [HttpPost]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<ServiceView>> Create(CreateService request, CancellationToken ct)
    {
        var result = await service.CreateServiceAsync(context, request, ct);
        return Created("/api/services", result);
    }
}
