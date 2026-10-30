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
        int pageSize = 20,
        bool? active = null
    ) => Ok(await team.ListAsync(query, page, pageSize, ct, active));

    [HttpPost]
    public async Task<IActionResult> Create(CreateTeamMember request, CancellationToken ct)
    {
        var member = await team.CreateAsync(request, ct);
        return Created("/api/team/members", member);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await team.DeleteAsync(id, ct);
        return NoContent();
    }

    // The temporary password is returned once, never cached.
    [HttpPost("{id:guid}/reset-password")]
    public async Task<IActionResult> ResetPassword(Guid id, CancellationToken ct)
    {
        var password = await team.ResetPasswordAsync(id, ct);
        Response.Headers.CacheControl = "no-store";
        return Ok(new { temporaryPassword = password });
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, UpdateTeamMember request, CancellationToken ct) =>
        Ok(await team.UpdateAsync(id, request, ct));

    [HttpPut("{id:guid}/permissions")]
    public async Task<IActionResult> SetPermissions(
        Guid id,
        SetTeamMemberPermissions request,
        CancellationToken ct
    ) => Ok(await team.SetPermissionsAsync(id, request, ct));

    [HttpPut("{id:guid}/assignments/{establishmentId:guid}")]
    public async Task<IActionResult> Assign(
        Guid id,
        Guid establishmentId,
        AssignTeamMember request,
        CancellationToken ct
    ) => Ok(await team.AssignAsync(id, establishmentId, request, ct));

    // Which agenda profiles a workspace has and whose they are (old profiles keep their appointments).
    [HttpGet("~/api/team/establishments/{establishmentId:guid}/agenda-profiles")]
    public async Task<IActionResult> AgendaProfiles(Guid establishmentId, CancellationToken ct) =>
        Ok(await team.ListAgendaProfilesAsync(establishmentId, ct));

    [HttpDelete("{id:guid}/assignments/{establishmentId:guid}")]
    public async Task<IActionResult> Revoke(Guid id, Guid establishmentId, int version, CancellationToken ct)
    {
        await team.RevokeAsync(id, establishmentId, version, ct);
        return NoContent();
    }
}
