using GabineteFlow.Api.Establishments;
using GabineteFlow.Api.Team;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Commercial;
using GabineteFlow.Domain.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/patients")]
[Authorize(Policy = "Clinic")]
public sealed class PatientsController(
    IPatientApplicationService patients,
    IXdCustomerApplicationService xdCustomers,
    PatientPrivacyService privacy,
    ClinicContext context
) : ControllerBase
{
    [HttpPost("search")]
    public async Task<ActionResult<PagedResult<PatientView>>> SearchPage(
        [FromBody] SearchPatientsRequest request,
        CancellationToken ct
    )
    {
        if (request.Archived && !User.IsInRole("Admin"))
        {
            return Forbid();
        }

        return Ok(
            await patients.PatientsPageAsync(
                context.ClinicId,
                request.Query,
                request.Page,
                request.PageSize,
                ct,
                request.Archived
            )
        );
    }

    // Deprecated for queries carrying personal data in URLs; kept for compatibility.
    [HttpGet("page")]
    public async Task<ActionResult<PagedResult<PatientView>>> Page(
        [FromQuery] string? query,
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        [FromQuery] bool archived = false
    )
    {
        if (archived && !User.IsInRole("Admin"))
        {
            return Forbid();
        }

        return Ok(await patients.PatientsPageAsync(context.ClinicId, query, page, pageSize, ct, archived));
    }

    // Deprecated for queries carrying personal data in URLs; kept for compatibility.
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<PatientView>>> Search(
        [FromQuery] string? query,
        [FromQuery] int? page,
        CancellationToken ct
    )
    {
        return Ok(await patients.SearchPatientsAsync(context.ClinicId, query, page, ct));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<PatientView>> Get(Guid id, CancellationToken ct)
    {
        return Ok(await patients.GetPatientAsync(context.ClinicId, id, ct));
    }

    [HttpGet("{id:guid}/appointments")]
    public async Task<ActionResult<PagedResult<PatientAppointmentHistoryItem>>> History(
        Guid id,
        CancellationToken ct,
        int page = 1,
        int pageSize = 20
    )
    {
        return Ok(await patients.PatientAppointmentHistoryAsync(context.ClinicId, id, page, pageSize, ct));
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<PatientView>> Update(Guid id, UpdatePatient request, CancellationToken ct)
    {
        return Ok(await patients.UpdatePatientAsync(context, id, request, ct));
    }

    [HttpPut("{id:guid}/active")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<PatientView>> SetActive(
        Guid id,
        ChangeActive request,
        CancellationToken ct
    )
    {
        return Ok(await patients.SetPatientActiveAsync(context, id, request, ct));
    }

    [HttpPost]
    [EmployeeAccess(EmployeeOperation.CreatePatient)]
    public async Task<ActionResult<PatientView>> Create(CreatePatient request, CancellationToken ct)
    {
        var patient = await patients.CreatePatientAsync(context, request, ct);
        return Created($"/api/patients/{patient.Id}", patient);
    }

    [HttpPost("import-from-xd")]
    [RequireModule(ModuleCatalog.XdSync)]
    public async Task<ActionResult<PatientView>> Import(XdCustomerRequest request, CancellationToken ct)
    {
        var patient = await xdCustomers.ImportPatientAsync(context, request.CustomerId, ct);
        return Created($"/api/patients/{patient.Id}", patient);
    }

    [HttpPut("{id:guid}/xd-reference")]
    [RequireModule(ModuleCatalog.XdSync)]
    public async Task<IActionResult> Link(Guid id, XdCustomerRequest request, CancellationToken ct)
    {
        await xdCustomers.LinkPatientAsync(context, id, request.CustomerId, ct);
        return NoContent();
    }

    [HttpGet("{id:guid}/clinical-records")]
    [Authorize(Roles = "Admin,Practitioner")]
    [EmployeeAccess(EmployeeOperation.OwnPatientsClinical)]
    public async Task<ActionResult<IReadOnlyList<ClinicalRecordView>>> GetClinicalTimeline(
        Guid id,
        CancellationToken ct
    )
    {
        return Ok(await privacy.ClinicalTimelineAsync(context, id, User.IsInRole("Admin"), ct));
        // every read of clinical data is audited
    }

    [HttpPost("{id:guid}/clinical-records")]
    [Authorize(Roles = "Admin,Practitioner")]
    [EmployeeAccess(EmployeeOperation.OwnPatientsClinical)]
    public async Task<ActionResult<ClinicalRecordView>> AddClinicalRecord(
        Guid id,
        [FromBody] CreateClinicalRecord request,
        CancellationToken ct
    )
    {
        string? key = null;
        if (Request.Headers.TryGetValue("Idempotency-Key", out var value))
        {
            if (value.Count > 1)
            {
                throw new DomainException("Idempotency-Key: envie apenas um cabeçalho.");
            }

            key = value.Count == 1 ? value[0] ?? string.Empty : string.Empty;
        }

        var record = await privacy.AddClinicalRecordAsync(
            context,
            id,
            request,
            User.IsInRole("Admin"),
            key,
            ct
        );
        return Created($"/api/patients/{id}/clinical-records/{record.Id}", record);
    }

    [HttpPut("{id:guid}/clinical-records/{recordId:guid}")]
    [Authorize(Roles = "Admin,Practitioner")]
    [EmployeeAccess(EmployeeOperation.OwnPatientsClinical)]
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
