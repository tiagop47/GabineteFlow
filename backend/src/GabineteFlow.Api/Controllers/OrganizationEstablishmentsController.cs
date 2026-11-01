using GabineteFlow.Api.Team;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/organization/establishments")]
[Authorize(Policy = "Clinic")]
public sealed class OrganizationEstablishmentsController(TeamAdministrationService team) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<GabineteFlow.Admin.Core.Dtos.EstablishmentView>>> List(
        CancellationToken ct
    ) => Ok(await team.ListEstablishmentsAsync(ct));

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<GabineteFlow.Admin.Core.Dtos.EstablishmentView>> Update(
        Guid id,
        UpdateOrganizationEstablishment request,
        CancellationToken ct
    ) => Ok(await team.UpdateEstablishmentAsync(id, request, ct));

    [HttpPost]
    public async Task<ActionResult<GabineteFlow.Admin.Core.Dtos.EstablishmentView>> Create(
        CreateOrganizationEstablishment request,
        CancellationToken ct
    )
    {
        var establishment = await team.CreateEstablishmentAsync(request, ct);
        return Created("/api/auth/establishments", establishment);
    }
}
