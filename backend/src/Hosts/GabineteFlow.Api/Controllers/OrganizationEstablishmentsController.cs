using GabineteFlow.Api.Team;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/organization/establishments")]
[Authorize(Policy = "Clinic")]
public sealed class OrganizationEstablishmentsController(IOrganizationEstablishmentService team)
    : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<OrganizationEstablishmentView>>> List(
        CancellationToken ct
    ) => Ok(await team.ListEstablishmentsAsync(ct));

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<OrganizationEstablishmentView>> Update(
        Guid id,
        UpdateOrganizationEstablishment request,
        CancellationToken ct
    ) => Ok(await team.UpdateEstablishmentAsync(id, request, ct));

    [HttpPost]
    public async Task<ActionResult<OrganizationEstablishmentView>> Create(
        CreateOrganizationEstablishment request,
        CancellationToken ct
    )
    {
        var establishment = await team.CreateEstablishmentAsync(request, ct);
        return Created("/api/auth/establishments", establishment);
    }
}
