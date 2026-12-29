using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/catalog-types")]
[Authorize(Policy = "Clinic")]
public sealed class CatalogTypesController(IWorkspaceCatalogApplicationService service, ClinicContext context)
    : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<CatalogTypeView>>> List(CancellationToken ct)
    {
        return Ok(await service.ListCatalogTypesAsync(context.ClinicId, ct));
    }

    [HttpPost]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<CatalogTypeView>> Create(CreateCatalogType request, CancellationToken ct)
    {
        var result = await service.CreateCatalogTypeAsync(context, request, ct);
        return Created($"/api/catalog-types/{result.Id}", result);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<CatalogTypeView>> Update(
        Guid id,
        UpdateCatalogType request,
        CancellationToken ct
    )
    {
        return Ok(await service.UpdateCatalogTypeAsync(context, id, request, ct));
    }

    /// <summary>Archives (active=false) or restores a type. Archived types stay on existing records only.</summary>
    [HttpPut("{id:guid}/active")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<CatalogTypeView>> SetActive(
        Guid id,
        ChangeActive request,
        CancellationToken ct
    )
    {
        return Ok(await service.SetCatalogTypeActiveAsync(context, id, request, ct));
    }
}
