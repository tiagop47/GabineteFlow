using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Admin.Api.Controllers;

[Route("admin/api/organizations/{organizationId:guid}/establishments")]
public sealed class EstablishmentsController(
    AdminApplicationService adminService,
    IAdminRepository repository
) : AdminControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(Guid organizationId, CancellationToken ct)
    {
        var establishments = await repository.ListEstablishmentsAsync(organizationId, ct);
        return Ok(establishments);
    }

    [HttpGet("{establishmentId:guid}")]
    public async Task<IActionResult> Get(Guid organizationId, Guid establishmentId, CancellationToken ct)
    {
        var establishment = await repository.GetEstablishmentAsync(establishmentId, ct);
        if (establishment is null || establishment.OrganizationId != organizationId)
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

        var view = new EstablishmentView(
            establishment.Id,
            establishment.OrganizationId,
            establishment.Name,
            establishment.TimeZone,
            establishment.Active,
            establishment.CreatedAt
        );
        return Ok(view);
    }

    [HttpPost]
    public async Task<IActionResult> Create(
        Guid organizationId,
        [FromBody] CreateEstablishmentRequest request,
        CancellationToken ct
    )
    {
        var view = await adminService.CreateEstablishmentAsync(CurrentActorId, organizationId, request, ct);
        return CreatedAtAction(nameof(Get), new { organizationId, establishmentId = view.Id }, view);
    }
}
