using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Admin.Api.Controllers;

[Route("admin/api/audit")]
public sealed class AuditController(AdminReadService queries) : AdminControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<CommercialAuditView>>> List(
        [FromQuery] Guid? targetId,
        [FromQuery] int limit = 50,
        CancellationToken ct = default
    )
    {
        var entries = await queries.ListAuditAsync(targetId, limit, ct);
        return Ok(entries);
    }
}
