using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Admin.Api.Controllers;

[Route("admin/api/organizations/{organizationId:guid}")]
public sealed class UsersController(AdminApplicationService adminService, AdminReadService queries)
    : AdminControllerBase
{
    [HttpGet("users")]
    public async Task<ActionResult<IReadOnlyList<UserAccessView>>> ListOrganizationUsers(
        Guid organizationId,
        CancellationToken ct
    )
    {
        return Ok(await queries.ListUserAccessesAsync(organizationId, null, ct));
    }

    [HttpGet("establishments/{establishmentId:guid}/users")]
    public async Task<ActionResult<IReadOnlyList<UserAccessView>>> ListEstablishmentUsers(
        Guid organizationId,
        Guid establishmentId,
        CancellationToken ct
    )
    {
        return Ok(await queries.ListUserAccessesAsync(organizationId, establishmentId, ct));
    }

    [HttpPost("establishments/{establishmentId:guid}/users")]
    public async Task<ActionResult<UserAccessView>> AssociateUser(
        Guid organizationId,
        Guid establishmentId,
        [FromBody] AssociateUserRequest request,
        CancellationToken ct
    )
    {
        var view = await adminService.AssociateUserAsync(
            CurrentActorId,
            organizationId,
            establishmentId,
            request,
            ct
        );
        return Ok(view);
    }

    [HttpDelete("establishments/{establishmentId:guid}/users/{userId}")]
    public async Task<IActionResult> RevokeUser(
        Guid organizationId,
        Guid establishmentId,
        string userId,
        CancellationToken ct
    )
    {
        await adminService.RevokeUserAccessAsync(CurrentActorId, organizationId, establishmentId, userId, ct);
        return NoContent();
    }
}
