using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Admin.Api.Controllers;

[Route("admin/api/organizations/{organizationId:guid}/establishments")]
public sealed class EstablishmentsController(AdminApplicationService adminService, AdminReadService queries)
    : AdminControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<EstablishmentView>>> List(
        Guid organizationId,
        CancellationToken ct
    )
    {
        var establishments = await queries.ListEstablishmentsAsync(organizationId, ct);
        return Ok(establishments);
    }

    [HttpGet("{establishmentId:guid}")]
    public async Task<ActionResult<EstablishmentView>> Get(
        Guid organizationId,
        Guid establishmentId,
        CancellationToken ct
    )
    {
        var establishment = await queries.GetEstablishmentAsync(organizationId, establishmentId, ct);
        if (establishment is null)
        {
            return NotFound(
                new ProblemDetails
                {
                    Title = "Estabelecimento não encontrado",
                    Detail =
                        $"O estabelecimento {establishmentId} não foi encontrado na organização {organizationId}.",
                    Status = StatusCodes.Status404NotFound,
                }
            );
        }

        return Ok(establishment);
    }

    [HttpPost]
    public async Task<ActionResult<EstablishmentView>> Create(
        Guid organizationId,
        [FromBody] CreateEstablishmentRequest request,
        CancellationToken ct
    )
    {
        var view = await adminService.CreateEstablishmentAsync(CurrentActorId, organizationId, request, ct);
        return CreatedAtAction(nameof(Get), new { organizationId, establishmentId = view.Id }, view);
    }
}
