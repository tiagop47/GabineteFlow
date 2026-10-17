using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/services")]
[Authorize(Policy = "Clinic")]
public sealed class ServicesController(IClinicApplicationService service, ClinicContext context) : ControllerBase
{
    [HttpGet("page")]
    [Authorize(Policy = "Admin")]
    public async Task<IActionResult> Page(
        [FromQuery] string? query,
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10
    ) =>
        Ok(await service.ServicesPageAsync(context.ClinicId, query, page, pageSize, ct));

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(await service.ListServicesAsync(context.ClinicId, ct));

    [HttpPost]
    [Authorize(Policy = "Admin")]
    public async Task<IActionResult> Create(CreateService request, CancellationToken ct)
    {
        var result = await service.CreateServiceAsync(context, request, ct);
        return Created("/api/services", result);
    }
}
