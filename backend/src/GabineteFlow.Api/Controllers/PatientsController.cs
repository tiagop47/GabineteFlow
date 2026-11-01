using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/patients")]
[Authorize(Policy = "Clinic")]
public sealed class PatientsController(
    IClinicApplicationService service,
    PatientPrivacyService privacy,
    ClinicContext context
) : ControllerBase
{
    [HttpGet("page")]
    public async Task<ActionResult<PagedResult<PatientView>>> Page(
        [FromQuery] string? query,
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10
    ) => Ok(await service.PatientsPageAsync(context.ClinicId, query, page, pageSize, ct));

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<PatientView>>> Search(
        [FromQuery] string? query,
        [FromQuery] int? page,
        CancellationToken ct
    ) => Ok(await service.SearchPatientsAsync(context.ClinicId, query, page, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<PatientView>> Get(Guid id, CancellationToken ct) =>
        Ok(await service.GetPatientAsync(context.ClinicId, id, ct));

    [HttpGet("{id:guid}/appointments")]
    public async Task<ActionResult<PagedResult<PatientAppointmentHistoryItem>>> History(
        Guid id,
        CancellationToken ct,
        int page = 1,
        int pageSize = 20
    ) => Ok(await service.PatientAppointmentHistoryAsync(context.ClinicId, id, page, pageSize, ct));

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<PatientView>> Update(
        Guid id,
        UpdatePatient request,
        CancellationToken ct
    ) => Ok(await service.UpdatePatientAsync(context, id, request, ct));

    [HttpPost]
    [GabineteFlow.Api.Team.EmployeeAccess(GabineteFlow.Api.Team.EmployeeOperation.CreatePatient)]
    public async Task<ActionResult<PatientView>> Create(CreatePatient request, CancellationToken ct)
    {
        var patient = await service.CreatePatientAsync(context, request, ct);
        return Created($"/api/patients/{patient.Id}", patient);
    }

    [HttpPost("import-from-xd")]
    public async Task<ActionResult<PatientView>> Import(XdCustomerRequest request, CancellationToken ct)
    {
        var patient = await service.ImportPatientAsync(context, request.CustomerId, ct);
        return Created($"/api/patients/{patient.Id}", patient);
    }

    [HttpPut("{id:guid}/xd-reference")]
    public async Task<IActionResult> Link(Guid id, XdCustomerRequest request, CancellationToken ct)
    {
        await service.LinkPatientAsync(context, id, request.CustomerId, ct);
        return NoContent();
    }

    [HttpGet("{id:guid}/clinical-records")]
    [Authorize(Roles = "Admin,Practitioner")]
    [GabineteFlow.Api.Team.EmployeeAccess(GabineteFlow.Api.Team.EmployeeOperation.OwnPatientsClinical)]
    public async Task<ActionResult<IReadOnlyList<ClinicalRecordView>>> GetClinicalTimeline(
        Guid id,
        CancellationToken ct
    ) => Ok(await privacy.ClinicalTimelineAsync(context, id, User.IsInRole("Admin"), ct)); // every read of clinical data is audited

    [HttpPost("{id:guid}/clinical-records")]
    [Authorize(Roles = "Admin,Practitioner")]
    [GabineteFlow.Api.Team.EmployeeAccess(GabineteFlow.Api.Team.EmployeeOperation.OwnPatientsClinical)]
    public async Task<ActionResult<ClinicalRecordView>> AddClinicalRecord(
        Guid id,
        [FromBody] CreateClinicalRecord request,
        CancellationToken ct
    )
    {
        var record = await privacy.AddClinicalRecordAsync(context, id, request, User.IsInRole("Admin"), ct);
        return Created($"/api/patients/{id}/clinical-records/{record.Id}", record);
    }

    [HttpPut("{id:guid}/clinical-records/{recordId:guid}")]
    [Authorize(Roles = "Admin,Practitioner")]
    [GabineteFlow.Api.Team.EmployeeAccess(GabineteFlow.Api.Team.EmployeeOperation.OwnPatientsClinical)]
    public async Task<ActionResult<ClinicalRecordView>> UpdateClinicalRecord(
        Guid id,
        Guid recordId,
        [FromBody] UpdateClinicalRecord request,
        CancellationToken ct
    )
    {
        var updated = await privacy.UpdateClinicalRecordAsync(
            context,
            id,
            recordId,
            request,
            User.IsInRole("Admin"),
            ct
        );
        return Ok(updated);
    }
}
