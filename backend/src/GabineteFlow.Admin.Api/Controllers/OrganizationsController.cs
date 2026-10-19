using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Admin.Api.Controllers;

[Route("admin/api/organizations")]
public sealed class OrganizationsController(AdminApplicationService adminService, IAdminRepository repository)
    : AdminControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var orgs = await repository.ListOrganizationsAsync(ct);
        return Ok(orgs);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var org = await repository.GetOrganizationAsync(id, ct);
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

        var view = new OrganizationView(
            org.Id,
            org.LegalName,
            org.TradeName,
            org.VatNumber,
            org.Status,
            org.CreatedAt
        );
        return Ok(view);
    }

    [HttpPost]
    public async Task<IActionResult> Create(
        [FromBody] CreateOrganizationRequest request,
        CancellationToken ct
    )
    {
        var view = await adminService.CreateOrganizationAsync(CurrentActorId, request, ct);
        return CreatedAtAction(nameof(Get), new { id = view.Id }, view);
    }
}
