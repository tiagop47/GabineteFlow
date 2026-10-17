using GabineteFlow.Admin.Core.Abstractions;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Admin.Api.Controllers;

[Route("admin/api/audit")]
public sealed class AuditController(IAdminRepository repository) : AdminControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] Guid? targetId,
        [FromQuery] int limit = 50,
        CancellationToken ct = default
    )
    {
        var entries = await repository.ListAuditEntriesAsync(targetId, limit, ct);
        return Ok(entries);
    }
}
