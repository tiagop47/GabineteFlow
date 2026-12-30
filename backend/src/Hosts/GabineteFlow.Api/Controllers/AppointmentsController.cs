using GabineteFlow.Api.Team;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Commercial;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/appointments")]
[Authorize(Policy = "Clinic")]
public sealed class AppointmentsController(
    IAppointmentApplicationService appointments,
    IPatientApplicationService patients,
    ClinicContext context,
    PatientPrivacyService privacy,
    SessionPacksApplicationService packs,
    AgendaAccessContext? access = null,
    AppointmentNotificationOutcome? notificationOutcome = null
) : ControllerBase
{
    // Deprecated for queries carrying personal data in URLs; kept for compatibility.
    [HttpGet("patient-options")]
    [EmployeeAccess(EmployeeOperation.Read)]
    public Task<ActionResult<IReadOnlyList<PatientOptionView>>> PatientOptions(
        [FromQuery] string? query,
        CancellationToken ct
    )
    {
        return BuildPatientOptionsAsync(query, ct);
    }

    [HttpPost("patient-options/search")]
    [EmployeeAccess(EmployeeOperation.SearchPatientOptions)]
    public Task<ActionResult<IReadOnlyList<PatientOptionView>>> SearchPatientOptions(
        [FromBody] SearchPatientOptionsRequest request,
        CancellationToken ct
    )
    {
        return BuildPatientOptionsAsync(request.Query, ct);
    }

    private async Task<ActionResult<IReadOnlyList<PatientOptionView>>> BuildPatientOptionsAsync(
        string? query,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(query) || query.Trim().Length < 2)
        {
            return Ok(Array.Empty<PatientOptionView>());
        }

        var patientsResult = await patients.SearchPatientsAsync(context.ClinicId, query, 1, ct);
        return Ok(
            patientsResult
                .Where(x => x.Active)
                .Take(20)
                .Select(x => new PatientOptionView(x.Id, x.Name, x.Active))
                .ToArray()
        );
    }

    [HttpPost]
    [EmployeeAccess(EmployeeOperation.ScheduleOwn)]
    public async Task<ActionResult<AppointmentResponse>> Schedule(
        ScheduleAppointment request,
        CancellationToken ct
    )
    {
        var created = await appointments.ScheduleAsync(
            context,
            request,
            Request.Headers["Idempotency-Key"].ToString(),
            ct
        );
        SetVersion(created.Appointment.Version);
        Response.Headers["Idempotency-Replayed"] = created.Replayed.ToString().ToLowerInvariant();
        AppointmentResponse view =
            access?.OwnAgendaOnly == true ? PersonalView(created.Appointment) : created.Appointment;
        return created.Replayed ? Ok(view) : Created($"/api/appointments/{created.Appointment.Id}", view);
    }

    [HttpPost("series/preview")]
    [EnableRateLimiting("appointment-series-preview")]
    [EmployeeAccess(EmployeeOperation.ScheduleOwn)]
    public async Task<ActionResult<AppointmentSeriesPreviewResponse>> PreviewSeries(
        PreviewAppointmentSeriesRequest request,
        CancellationToken ct
    )
    {
        return Ok(await appointments.PreviewSeriesAsync(context, request, ct));
    }

    [HttpPost("series")]
    [EmployeeAccess(EmployeeOperation.ScheduleOwn)]
    public async Task<ActionResult<ScheduleAppointmentSeriesResponse>> ScheduleSeries(
        ScheduleAppointmentSeriesRequest request,
        CancellationToken ct
    )
    {
        var created = await appointments.ScheduleSeriesAsync(
            context,
            request,
            Request.Headers["Idempotency-Key"].ToString(),
            ct
        );
        Response.Headers["Idempotency-Replayed"] = created.Replayed.ToString().ToLowerInvariant();
        IReadOnlyList<AppointmentResponse> views =
            access?.OwnAgendaOnly == true
                ? created.Appointments.Select(PersonalView).ToArray()
                : created.Appointments;
        var response = new ScheduleAppointmentSeriesResponse(views, created.Replayed);
        return created.Replayed ? Ok(response) : Created("/api/appointments", response);
    }

    [HttpGet("{id:guid}")]
    [EmployeeAccess(EmployeeOperation.Read)]
    public async Task<ActionResult<AppointmentDetailsResponse>> Get(
        Guid id,
        [FromQuery] bool? enrichXd,
        CancellationToken ct
    )
    {
        Response.Headers.CacheControl = "no-store";
        var enrich = access?.OwnAgendaOnly != true && enrichXd == true;
        var canEnrich =
            enrich
            && HttpContext.Features.Get<EstablishmentExecutionContext>() is { } tenant
            && ModuleCatalog.IsLicensed(tenant.ActiveModules, ModuleCatalog.XdSync);
        var result = await appointments.GetAppointmentAsync(context.ClinicId, id, canEnrich, ct);
        if (enrich && !canEnrich)
        {
            result = result with { Xd = new XdEnrichment("NotAvailable", null, null) };
        }

        SetVersion(result.Appointment.Version);
        return access?.OwnAgendaOnly == true
            ? Ok(
                new PersonalAppointmentDetails(
                    PersonalView(result.Appointment),
                    result.Contact,
                    new XdEnrichment("NotAvailable", null, null)
                )
            )
            : Ok(result);
    }

    [HttpGet]
    [EmployeeAccess(EmployeeOperation.Read)]
    public async Task<ActionResult<IReadOnlyList<AppointmentResponse>>> List(
        [FromQuery] string from,
        [FromQuery] string to,
        [FromQuery] Guid? patientId,
        CancellationToken ct
    )
    {
        var items = await appointments.ListAppointmentsAsync(context.ClinicId, from, to, patientId, ct);
        return access?.OwnAgendaOnly == true ? Ok(items.Select(PersonalView).ToArray()) : Ok(items);
    }

    private static PersonalAppointmentView PersonalView(AppointmentView item)
    {
        return new PersonalAppointmentView(
            item.Id,
            item.PatientId,
            item.PatientName,
            item.ServiceId,
            item.ServiceName,
            item.PractitionerId,
            item.PractitionerName,
            item.StartsAt,
            item.EndsAt,
            item.Status,
            item.Version,
            item.Attendance,
            item.ClinicalAccessAuthorized,
            item.PaymentRecorded,
            item.Notice,
            item.RescheduleRequestedAt,
            item.RescheduleRequestNote
        );
    }

    /// <summary>
    ///     Clinical pre-intake of one appointment: reception is refused by role, practitioners only for
    ///     their own authorized appointments. Every authorized read is audited; non-submitted states return 204.
    /// </summary>
    [HttpGet("{id:guid}/pre-intake")]
    [Authorize(Roles = "Admin,Practitioner")]
    [EmployeeAccess(EmployeeOperation.OwnPatientsClinical)]
    public async Task<ActionResult<ClinicalPreIntakeView>> PreIntake(Guid id, CancellationToken ct)
    {
        var view = await privacy.AppointmentPreIntakeAsync(context, id, User.IsInRole("Admin"), ct);
        return view is null ? NoContent() : Ok(view);
    }

    [HttpPost("{id:guid}/authorize-clinical-access")]
    [Authorize(Roles = "Admin,Reception")]
    public async Task<ActionResult<AppointmentView>> AuthorizeClinicalAccess(Guid id, CancellationToken ct)
    {
        var result = await appointments.AuthorizeClinicalAccessAsync(context, id, Version(), ct);
        SetVersion(result.Version);
        return Ok(result);
    }

    [HttpPost("{id:guid}/settle-free")]
    [Authorize(Roles = "Admin,Reception")]
    public async Task<ActionResult<AppointmentResponse>> SettleFree(Guid id, CancellationToken ct)
    {
        var result = await appointments.SettleFreeAppointmentAsync(context, id, Version(), ct);
        SetVersion(result.Version);
        return access?.OwnAgendaOnly == true ? Ok(PersonalView(result)) : Ok(result);
    }

    /// <summary>
    ///     Settles the appointment with one session of a patient pack. Shares the atomic
    ///     PaymentRecorded claim with cash movements and settle-free, so an appointment is billed once.
    /// </summary>
    [HttpPost("{id:guid}/settle-pack")]
    [Authorize(Roles = "Admin,Reception")]
    public async Task<ActionResult<SettleWithPackResponse>> SettlePack(
        Guid id,
        SettleAppointmentWithPackRequest request,
        CancellationToken ct
    )
    {
        return Ok(
            await packs.SettleAppointmentWithPackAsync(
                context,
                id,
                request.PackId,
                Request.Headers["Idempotency-Key"].ToString(),
                ct
            )
        );
    }

    [HttpPost("{id:guid}/attendance")]
    [EmployeeAccess(EmployeeOperation.ManageOwn)]
    public async Task<ActionResult<AppointmentResponse>> Attendance(
        Guid id,
        AttendanceRequest request,
        CancellationToken ct
    )
    {
        var result = await appointments.RecordAttendanceAsync(
            context,
            id,
            Version(),
            request.State,
            false,
            ct
        );
        SetVersion(result.Version);
        return access?.OwnAgendaOnly == true ? Ok(PersonalView(result)) : Ok(result);
    }

    [HttpPost("{id:guid}/arrival")]
    [EmployeeAccess(EmployeeOperation.ReceiveClient)]
    public async Task<ActionResult<PersonalAppointmentView>> Arrival(Guid id, CancellationToken ct)
    {
        var result = await appointments.RecordAttendanceAsync(context, id, Version(), "Arrived", true, ct);
        SetVersion(result.Version);
        // Reception assistance never discloses notes, prices or payment records to a colleague.
        return Ok(PersonalView(result));
    }

    [HttpPost("{id:guid}/confirm")]
    [EmployeeAccess(EmployeeOperation.ManageOwn)]
    public Task<ActionResult<AppointmentResponse>> Confirm(Guid id, CancellationToken ct)
    {
        return Transition(id, AppointmentStatus.Confirmed, ct);
    }

    [HttpPost("{id:guid}/complete")]
    [EmployeeAccess(EmployeeOperation.ManageOwn)]
    public Task<ActionResult<AppointmentResponse>> Complete(Guid id, CancellationToken ct)
    {
        return Transition(id, AppointmentStatus.Completed, ct);
    }

    [HttpPost("{id:guid}/cancel")]
    [EmployeeAccess(EmployeeOperation.ManageOwn)]
    public Task<ActionResult<AppointmentResponse>> Cancel(Guid id, CancellationToken ct)
    {
        return Transition(id, AppointmentStatus.Cancelled, ct);
    }

    [HttpPost("{id:guid}/no-show")]
    [EmployeeAccess(EmployeeOperation.ManageOwn)]
    public Task<ActionResult<AppointmentResponse>> NoShow(Guid id, CancellationToken ct)
    {
        return Transition(id, AppointmentStatus.NoShow, ct);
    }

    private async Task<ActionResult<AppointmentResponse>> Transition(
        Guid id,
        AppointmentStatus status,
        CancellationToken ct
    )
    {
        var result = await appointments.TransitionAsync(context, id, Version(), status, ct);
        if (status == AppointmentStatus.Cancelled && notificationOutcome is not null)
        {
            var outcome = notificationOutcome.TakeCancelled(result.Id);
            result = result with
            {
                Notice = outcome is not null
                    ? new AppointmentNotice(outcome.Channel, outcome.Status, outcome.Reason)
                    : new AppointmentNotice(null, PlannedNoticeOutcome.NoneStatus, "pending_approval"),
            };
        }

        SetVersion(result.Version);
        return access?.OwnAgendaOnly == true ? Ok(PersonalView(result)) : Ok(result);
    }

    [HttpPost("{id:guid}/reschedule")]
    [EmployeeAccess(EmployeeOperation.ManageOwn)]
    public async Task<ActionResult<AppointmentResponse>> Reschedule(
        Guid id,
        RescheduleAppointment request,
        CancellationToken ct
    )
    {
        var result = await appointments.RescheduleAsync(context, id, Version(), request, ct);
        if (notificationOutcome is not null)
        {
            var outcome = notificationOutcome.TakeRescheduled(result.Id);
            result = result with
            {
                Notice = outcome is not null
                    ? new AppointmentNotice(outcome.Channel, outcome.Status, outcome.Reason)
                    : new AppointmentNotice(null, PlannedNoticeOutcome.NoneStatus, "no_schedule_change"),
            };
        }

        SetVersion(result.Version);
        return access?.OwnAgendaOnly == true ? Ok(PersonalView(result)) : Ok(result);
    }

    private void SetVersion(int version)
    {
        Response.Headers.ETag = $"\"{version}\"";
    }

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
        {
            throw new DomainException("Envie If-Match com o ETag recebido, por exemplo \"1\".");
        }

        return version;
    }

    public sealed record AttendanceRequest(string State);
}
