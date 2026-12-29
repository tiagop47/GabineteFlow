using GabineteFlow.Api.Establishments;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace GabineteFlow.Api.Controllers;

/// <summary>
///     Clinic side of online booking: the page configuration (Admin) and accepting pending requests
///     (Admin and Reception; employees are denied by the employee filter because no action carries EmployeeAccess).
///     Declining a request uses the ordinary appointment cancel.
/// </summary>
[ApiController]
[Route("api/online-booking")]
[RequireModule(OnlineBookingModule.Code)]
public sealed class OnlineBookingController(OnlineBookingService booking, ClinicContext context)
    : ControllerBase
{
    [HttpGet("readiness")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<OnlineBookingReadiness>> Readiness(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await booking.GetReadinessAsync(context.ClinicId, ct));
    }

    [HttpGet("settings")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<OnlineBookingSettingsView>> Settings(CancellationToken ct)
    {
        return await booking.GetSettingsAsync(context.ClinicId, ct) is { } settings
            ? Ok(settings)
            : NoContent();
    }

    [HttpPut("settings")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<OnlineBookingSettingsView>> Save(
        [FromBody] SaveOnlineBookingSettings request,
        CancellationToken ct
    )
    {
        return Ok(await booking.SaveSettingsAsync(context, request, ct));
    }

    [HttpGet("profile")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<PublicProfileView>> Profile(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await booking.GetProfileAsync(context.ClinicId, ct));
    }

    [HttpPut("profile")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<PublicProfileView>> SaveProfile(
        [FromBody] SavePublicProfile request,
        CancellationToken ct
    )
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await booking.SaveProfileAsync(context, request, ct));
    }

    [HttpGet("requests")]
    [Authorize(Policy = "Clinic")]
    public async Task<ActionResult<IReadOnlyList<PendingOnlineRequest>>> Pending(CancellationToken ct)
    {
        if (!User.IsInRole("Admin") && !User.IsInRole("Reception"))
        {
            throw new NotFoundException();
        }

        Response.Headers.CacheControl = "no-store";
        return Ok(await booking.ListPendingAsync(context.ClinicId, ct));
    }

    [HttpGet("requests/{id:guid}/proposal-slots")]
    [Authorize(Policy = "Clinic")]
    public async Task<ActionResult<IReadOnlyList<PublicSlot>>> ProposalSlots(
        Guid id,
        [FromQuery] string date,
        CancellationToken ct
    )
    {
        if (!User.IsInRole("Admin") && !User.IsInRole("Reception"))
        {
            throw new NotFoundException();
        }

        Response.Headers.CacheControl = "no-store";
        return Ok(await booking.GetProposalSlotsAsync(context.ClinicId, id, date, ct));
    }

    [HttpPost("requests/{id:guid}/propose")]
    [Authorize(Policy = "Clinic")]
    public async Task<ActionResult<PendingOnlineRequest>> Propose(
        Guid id,
        [FromBody] ProposeOnlineRequest request,
        CancellationToken ct
    )
    {
        var value = Request.Headers.IfMatch.ToString().Trim('"');
        if (!int.TryParse(value, out var version) || version < 1)
        {
            return Problem(statusCode: 428, title: "Indique a versão da marcação no cabeçalho If-Match.");
        }

        if (!User.IsInRole("Admin") && !User.IsInRole("Reception"))
        {
            throw new NotFoundException();
        }

        Response.Headers.CacheControl = "no-store";
        var result = await booking.ProposeAsync(context, id, version, request, ct);
        Response.Headers.ETag = $"\"{result.Version}\"";
        return Ok(result);
    }

    [HttpPost("requests/{id:guid}/approve")]
    [Authorize(Policy = "Clinic")]
    public async Task<ActionResult<AppointmentView>> Approve(
        Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ApproveOnlineRequest? request,
        CancellationToken ct
    )
    {
        var value = Request.Headers.IfMatch.ToString().Trim('"');
        if (!int.TryParse(value, out var version))
        {
            return Problem(statusCode: 428, title: "Indique a versão da marcação no cabeçalho If-Match.");
        }

        if (!User.IsInRole("Admin") && !User.IsInRole("Reception"))
        {
            throw new NotFoundException();
        }

        var result = await booking.ApproveAsync(context, id, version, request?.ExistingPatientId, ct);
        Response.Headers.ETag = $"\"{result.Version}\"";
        return Ok(result);
    }
}
