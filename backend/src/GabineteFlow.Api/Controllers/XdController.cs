using GabineteFlow.Api.Establishments;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/integrations/xd")]
[Authorize(Policy = "Clinic")]
[RequireModule("XdSync")]
public sealed class XdController(IClinicApplicationService service, ClinicContext context) : ControllerBase
{
    [HttpGet("capabilities")]
    public ActionResult<XdCapabilities> Capabilities() => Ok(service.GetXdCapabilities());

    [HttpGet("customers")]
    public async Task<ActionResult<IReadOnlyList<XdCustomer>>> Search(
        [FromQuery] string query,
        [FromQuery] int? afterId,
        CancellationToken ct
    ) => Ok(await service.SearchXdCustomersAsync(query, afterId, ct));

    [HttpGet("employees")]
    public async Task<ActionResult<IReadOnlyList<XdEmployee>>> Employees(CancellationToken ct) =>
        Ok(await service.GetXdEmployeesAsync(ct));

    [HttpPost("sync")]
    public async Task<ActionResult<XdSyncResult>> Sync(CancellationToken ct) =>
        Ok(await service.SyncAllXdCustomersAsync(context, ct));
}
