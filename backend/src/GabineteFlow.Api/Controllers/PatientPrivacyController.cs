using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

/// <summary>GDPR data-subject requests: access/portability and erasure. Admin only, always audited.</summary>
[ApiController]
[Route("api/patients/{id:guid}")]
[Authorize(Policy = "Admin")]
public sealed class PatientPrivacyController(PatientPrivacyService privacy, ClinicContext context) : ControllerBase
{
    [HttpGet("export")]
    public async Task<IActionResult> Export(Guid id, CancellationToken ct)
    {
        var export = await privacy.ExportAsync(context, id, ct);
        Response.Headers.CacheControl = "no-store";
        Response.Headers.ContentDisposition = $"attachment; filename=\"paciente-{id:N}.json\"";
        return Ok(export);
    }

    [HttpPost("anonymize")]
    public async Task<IActionResult> Anonymize(Guid id, [FromBody] AnonymizePatient request, CancellationToken ct)
    {
        await privacy.AnonymizeAsync(context, id, request, ct);
        return NoContent();
    }
}
