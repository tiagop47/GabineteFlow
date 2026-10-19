using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Admin.Api.Controllers;

[Route("admin/api/organizations/{organizationId:guid}")]
public sealed class UsersController(AdminApplicationService adminService, IAdminRepository repository)
    : AdminControllerBase
{
    [HttpGet("users")]
    public async Task<IActionResult> ListOrganizationUsers(Guid organizationId, CancellationToken ct)
    {
        var accesses = await repository.ListUserAccessesByOrganizationAsync(organizationId, ct);
        var views = accesses
            .Select(a => new UserAccessView(
                a.Id,
                a.OrganizationId,
                a.EstablishmentId,
                a.UserId,
                a.Role,
                a.Active,
                a.GrantedAt
            ))
            .ToList();
        return Ok(views);
    }

    [HttpGet("establishments/{establishmentId:guid}/users")]
    public async Task<IActionResult> ListEstablishmentUsers(
        Guid organizationId,
        Guid establishmentId,
        CancellationToken ct
    )
    {
        var accesses = await repository.ListUserAccessesByEstablishmentAsync(establishmentId, ct);
        var views = accesses
            .Where(a => a.OrganizationId == organizationId)
            .Select(a => new UserAccessView(
                a.Id,
                a.OrganizationId,
                a.EstablishmentId,
                a.UserId,
                a.Role,
                a.Active,
                a.GrantedAt
            ))
            .ToList();
        return Ok(views);
    }

    [HttpPost("establishments/{establishmentId:guid}/users")]
    public async Task<IActionResult> AssociateUser(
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
