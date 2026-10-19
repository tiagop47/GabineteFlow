using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Admin.Api.Controllers;

[Route("admin/api/organizations/{organizationId:guid}/subscription")]
public sealed class SubscriptionsController(AdminApplicationService adminService) : AdminControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(Guid organizationId, CancellationToken ct)
    {
        var subscription = await adminService.GetSubscriptionAsync(organizationId, ct);
        return Ok(subscription);
    }

    [HttpPost("suspend")]
    public async Task<IActionResult> Suspend(
        Guid organizationId,
        [FromBody] SuspendSubscriptionRequest request,
        CancellationToken ct
    )
    {
        await adminService.SuspendSubscriptionAsync(CurrentActorId, organizationId, request, ct);
        var updated = await adminService.GetSubscriptionAsync(organizationId, ct);
        return Ok(updated);
    }

    [HttpPost("reactivate")]
    public async Task<IActionResult> Reactivate(
        Guid organizationId,
        [FromBody] ReactivateSubscriptionRequest? request,
        CancellationToken ct
    )
    {
        await adminService.ReactivateSubscriptionAsync(
            CurrentActorId,
            organizationId,
            request?.NewPeriodEnd,
            ct
        );
        var updated = await adminService.GetSubscriptionAsync(organizationId, ct);
        return Ok(updated);
    }

    [HttpPost("modules")]
    public async Task<IActionResult> AssignModule(
        Guid organizationId,
        [FromBody] AssignModuleRequest request,
        CancellationToken ct
    )
    {
        await adminService.AssignModuleAsync(CurrentActorId, organizationId, request, ct);
        var updated = await adminService.GetSubscriptionAsync(organizationId, ct);
        return Ok(updated);
    }
}

public sealed record ReactivateSubscriptionRequest(DateTimeOffset? NewPeriodEnd);
