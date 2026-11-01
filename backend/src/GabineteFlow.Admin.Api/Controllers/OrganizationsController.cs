using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Admin.Api.Controllers;

[Route("admin/api/organizations")]
public sealed class OrganizationsController(AdminApplicationService adminService, AdminReadService queries)
    : AdminControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<OrganizationView>>> List(CancellationToken ct)
    {
        var orgs = await queries.ListOrganizationsAsync(ct);
        return Ok(orgs);
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<OrganizationView>> Get(Guid id, CancellationToken ct)
    {
        var org = await queries.GetOrganizationAsync(id, ct);
        if (org is null)
        {
            return NotFound(
                new ProblemDetails
                {
                    Title = "Organização não encontrada",
                    Detail = $"A organização com ID {id} não foi encontrada.",
                    Status = StatusCodes.Status404NotFound,
                }
            );
        }

        return Ok(org);
    }

    [HttpPost]
    public async Task<ActionResult<OrganizationView>> Create(
        [FromBody] CreateOrganizationRequest request,
        CancellationToken ct
    )
    {
        var view = await adminService.CreateOrganizationAsync(CurrentActorId, request, ct);
        return CreatedAtAction(nameof(Get), new { id = view.Id }, view);
    }
}
