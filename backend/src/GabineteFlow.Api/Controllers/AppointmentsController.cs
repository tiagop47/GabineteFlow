using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/appointments")]
[Authorize(Policy = "Clinic")]
public sealed class AppointmentsController(IClinicApplicationService service, ClinicContext context) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Schedule(ScheduleAppointment request, CancellationToken ct)
    {
        var created = await service.ScheduleAsync(
            context,
            request,
            Request.Headers["Idempotency-Key"].ToString(),
            ct
        );
        SetVersion(created.Appointment.Version);
        Response.Headers["Idempotency-Replayed"] = created.Replayed.ToString().ToLowerInvariant();
        return created.Replayed
            ? Ok(created.Appointment)
            : Created($"/api/appointments/{created.Appointment.Id}", created.Appointment);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, [FromQuery] bool? enrichXd, CancellationToken ct)
    {
        var result = await service.GetAppointmentAsync(context.ClinicId, id, enrichXd ?? false, ct);
        SetVersion(result.Appointment.Version);
        return Ok(result);
    }

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] string from,
        [FromQuery] string to,
        [FromQuery] Guid? patientId,
        CancellationToken ct
    ) => Ok(await service.ListAppointmentsAsync(context.ClinicId, from, to, patientId, ct));

    [HttpPost("{id:guid}/confirm")]
    public Task<IActionResult> Confirm(Guid id, CancellationToken ct) =>
        Transition(id, AppointmentStatus.Confirmed, ct);

    [HttpPost("{id:guid}/complete")]
    public Task<IActionResult> Complete(Guid id, CancellationToken ct) =>
        Transition(id, AppointmentStatus.Completed, ct);

    [HttpPost("{id:guid}/cancel")]
    public Task<IActionResult> Cancel(Guid id, CancellationToken ct) =>
        Transition(id, AppointmentStatus.Cancelled, ct);

    [HttpPost("{id:guid}/no-show")]
    public Task<IActionResult> NoShow(Guid id, CancellationToken ct) =>
        Transition(id, AppointmentStatus.NoShow, ct);

    private async Task<IActionResult> Transition(Guid id, AppointmentStatus status, CancellationToken ct)
    {
        var result = await service.TransitionAsync(context, id, Version(), status, ct);
        SetVersion(result.Version);
        return Ok(result);
    }

    [HttpPost("{id:guid}/reschedule")]
    public async Task<IActionResult> Reschedule(Guid id, RescheduleAppointment request, CancellationToken ct)
    {
        var result = await service.RescheduleAsync(context, id, Version(), request, ct);
        SetVersion(result.Version);
        return Ok(result);
    }

    private void SetVersion(int version) => Response.Headers.ETag = $"\"{version}\"";

    private int Version()
    {
        var value = Request.Headers.IfMatch.ToString();
        if (
            value.Length < 3
            || value[0] != '"'
            || value[^1] != '"'
            || !int.TryParse(value[1..^1], out var version)
            || version < 1
        )
            throw new DomainException("Envie If-Match com o ETag recebido, por exemplo \"1\".");
        return version;
    }
}
