using GabineteFlow.Api.Team;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/team/members")]
[Authorize(Policy = "Clinic")]
public sealed class TeamController(TeamAdministrationService team) : ControllerBase
{
    [HttpPost("self")]
    public async Task<IActionResult> EnsureLeader(CancellationToken ct) =>
        Ok(await team.EnsureLeaderMemberAsync(ct));

    [HttpGet]
    public async Task<IActionResult> List(
        CancellationToken ct,
        string? query = null,
        int page = 1,
        int pageSize = 20
    ) => Ok(await team.ListAsync(query, page, pageSize, ct));

    [HttpPost]
    public async Task<IActionResult> Create(CreateTeamMember request, CancellationToken ct)
    {
        var member = await team.CreateAsync(request, ct);
        return Created("/api/team/members", member);
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, UpdateTeamMember request, CancellationToken ct) =>
        Ok(await team.UpdateAsync(id, request, ct));

    [HttpPut("{id:guid}/assignments/{establishmentId:guid}")]
    public async Task<IActionResult> Assign(
        Guid id,
        Guid establishmentId,
        AssignTeamMember request,
        CancellationToken ct
    ) => Ok(await team.AssignAsync(id, establishmentId, request, ct));

    [HttpDelete("{id:guid}/assignments/{establishmentId:guid}")]
    public async Task<IActionResult> Revoke(Guid id, Guid establishmentId, int version, CancellationToken ct)
    {
        await team.RevokeAsync(id, establishmentId, version, ct);
        return NoContent();
    }
}
