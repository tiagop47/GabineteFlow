using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/integrations/xd")]
[Authorize(Policy = "Clinic")]
public sealed class XdController(IClinicApplicationService service, ClinicContext context) : ControllerBase
{
    [HttpGet("capabilities")]
    public IActionResult Capabilities() => Ok(service.GetXdCapabilities());

    [HttpGet("customers")]
    public async Task<IActionResult> Search(
        [FromQuery] string query,
        [FromQuery] int? afterId,
        CancellationToken ct
    ) => Ok(await service.SearchXdCustomersAsync(query, afterId, ct));

    [HttpPost("sync")]
    public async Task<IActionResult> Sync(CancellationToken ct) =>
        Ok(await service.SyncAllXdCustomersAsync(context, ct));
}
