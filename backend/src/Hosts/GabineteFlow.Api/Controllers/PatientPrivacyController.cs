using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

/// <summary>GDPR data-subject requests: access/portability and erasure. Admin only, always audited.</summary>
[ApiController]
[Route("api/patients/{id:guid}")]
[Authorize(Policy = "Admin")]
public sealed class PatientPrivacyController(PatientPrivacyService privacy, ClinicContext context)
    : ControllerBase
{
    [HttpGet("communication-preferences")]
    public async Task<ActionResult<PatientContactPreferencesView>> CommunicationPreferences(
        Guid id,
        CancellationToken ct
    )
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await privacy.GetCommunicationPreferencesAsync(context, id, ct));
    }

    [HttpPut("communication-preferences")]
    public async Task<ActionResult<PatientContactPreferencesView>> UpdateCommunicationPreferences(
        Guid id,
        [FromBody] UpdatePatientContactPreferencesRequest request,
        CancellationToken ct
    )
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await privacy.UpdateCommunicationPreferencesAsync(context, id, request, ct));
    }

    [HttpGet("export")]
    public async Task<ActionResult<PatientExport>> Export(Guid id, CancellationToken ct)
    {
        var export = await privacy.ExportAsync(context, id, ct);
        Response.Headers.CacheControl = "no-store";
        Response.Headers.ContentDisposition = $"attachment; filename=\"cliente-{id:N}.json\"";
        return Ok(export);
    }

    [HttpPost("anonymize")]
    public async Task<IActionResult> Anonymize(
        Guid id,
        [FromBody] AnonymizePatient request,
        CancellationToken ct
    )
    {
        await privacy.AnonymizeAsync(context, id, request, ct);
        return NoContent();
    }
}
