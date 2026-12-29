using GabineteFlow.Api.Team;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/practitioners")]
[Authorize(Policy = "Clinic")]
public sealed class PractitionersController(
    IWorkspaceCatalogApplicationService service,
    ClinicContext context
) : ControllerBase
{
    [HttpGet("page")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<PagedResult<PractitionerView>>> Page(
        [FromQuery] string? query,
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10
    )
    {
        return Ok(await service.PractitionersPageAsync(context.ClinicId, query, page, pageSize, ct));
    }

    [HttpGet]
    [EmployeeAccess(EmployeeOperation.Read)]
    public async Task<ActionResult<IReadOnlyList<PractitionerView>>> List(CancellationToken ct)
    {
        return Ok(await service.ListPractitionersAsync(context.ClinicId, ct));
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<PractitionerView>> Update(
        Guid id,
        UpdatePractitioner request,
        CancellationToken ct
    )
    {
        return Ok(await service.UpdatePractitionerAsync(context, id, request, ct));
    }

    [HttpPost]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<PractitionerView>> Create(CreatePractitioner request, CancellationToken ct)
    {
        if (HttpContext.Features.Get<EstablishmentExecutionContext>() is not null)
        {
            throw new DomainException(
                "Crie a conta em Funcionários e atribua o gabinete para criar a agenda dessa pessoa."
            );
        }

        var result = await service.CreatePractitionerAsync(context, request, ct);
        return Created("/api/practitioners", result);
    }
}
