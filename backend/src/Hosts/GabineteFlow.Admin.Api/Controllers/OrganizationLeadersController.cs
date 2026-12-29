using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Admin.Api.Controllers;

[Route("admin/api/organizations/{organizationId:guid}/leaders")]
public sealed class OrganizationLeadersController(OrganizationLeaderAdministrationService service)
    : AdminControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<OrganizationLeaderView>>> List(
        Guid organizationId,
        CancellationToken ct
    )
    {
        return Ok(await service.ListAsync(organizationId, ct));
    }

    [HttpPut("{userId}")]
    public async Task<ActionResult<OrganizationLeaderView>> Set(
        Guid organizationId,
        string userId,
        SetLeader request,
        CancellationToken ct
    )
    {
        var result = await service.SetAsync(CurrentActorId, organizationId, userId, request, ct);
        return result is not null
            ? Ok(result)
            : StatusCode(
                412,
                new ProblemDetails
                {
                    Status = 412,
                    Title = "A liderança foi alterada. Atualize antes de guardar.",
                }
            );
    }
}
