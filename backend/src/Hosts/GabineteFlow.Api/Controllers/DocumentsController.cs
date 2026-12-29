using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

/// <summary>
///     Team side of tablet signatures (slice A: RGPD/marketing consent, included in Core). Practitioners
///     are refused by the employee filter (no [EmployeeAccess]); proofs and revocations are leader-only in the
///     service.
/// </summary>
[ApiController]
[Route("api/documents")]
[Authorize(Policy = "Clinic", Roles = "Admin,Reception")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DocumentsController(
    IDocumentTemplateService templates,
    ISigningRequestService requests,
    IStaffPinService pins
) : ControllerBase
{
    private EstablishmentExecutionContext Tenant =>
        HttpContext.Features.Get<EstablishmentExecutionContext>()!;

    [HttpGet("templates")]
    public async Task<ActionResult<IReadOnlyList<DocumentTemplateView>>> Templates(
        CancellationToken ct,
        DocumentKind? kind = null
    )
    {
        return Ok(await templates.ListTemplatesAsync(Tenant, kind, ct));
    }

    [HttpPost("templates/{templateKey}/versions")]
    public async Task<ActionResult<DocumentTemplateView>> Publish(
        string templateKey,
        PublishDocumentTemplate request,
        CancellationToken ct
    )
    {
        var published = await templates.PublishTemplateAsync(Tenant, templateKey, request, ct);
        return Created($"/api/documents/templates?kind={published.Kind}", published);
    }

    // The access secret is returned once and never cached.
    [HttpPost("signing-requests")]
    public async Task<ActionResult<SigningRequestCreated>> CreateRequest(
        CreateSigningRequest request,
        CancellationToken ct
    )
    {
        var created = await requests.CreateRequestAsync(Tenant, request, ct);
        return Created($"/api/documents/signing-requests/{created.RequestId}", created);
    }

    [HttpGet("signing-requests")]
    public async Task<ActionResult<IReadOnlyList<SigningRequestView>>> Requests(
        Guid patientId,
        CancellationToken ct
    )
    {
        return Ok(await requests.ListRequestsAsync(Tenant, patientId, ct));
    }

    [HttpGet("signing-requests/{id:guid}")]
    public async Task<ActionResult<SigningRequestView>> GetRequest(Guid id, CancellationToken ct)
    {
        return Ok(await requests.GetRequestAsync(Tenant, id, ct));
    }

    [HttpPost("signing-requests/{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct)
    {
        await requests.CancelRequestAsync(Tenant, id, ct);
        return NoContent();
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<SignedDocumentView>> Document(Guid id, CancellationToken ct)
    {
        return Ok(await requests.GetDocumentAsync(Tenant, id, ct));
    }

    [HttpGet("{id:guid}/copy")]
    public async Task<ActionResult<SignedDocumentCopy>> Copy(Guid id, CancellationToken ct)
    {
        return Ok(await requests.GetDocumentCopyAsync(Tenant, id, ct));
    }

    [HttpPost("{id:guid}/revocations")]
    public async Task<ActionResult<DocumentRevocationView>> Revoke(
        Guid id,
        RevokeSignedDocument request,
        CancellationToken ct
    )
    {
        var (revocation, created) = await requests.RevokeAsync(Tenant, id, request, ct);
        return created ? StatusCode(StatusCodes.Status201Created, revocation) : Ok(revocation);
    }

    // Exit PIN of the tablet signing mode: the leader for anyone in the organization, a member for themselves.
    [HttpPut("~/api/team/members/{id:guid}/pin")]
    public async Task<IActionResult> SetPin(Guid id, SetStaffPin request, CancellationToken ct)
    {
        await pins.SetPinAsync(Tenant, id, request, ct);
        return NoContent();
    }

    [HttpDelete("~/api/team/members/{id:guid}/pin")]
    public async Task<IActionResult> RemovePin(Guid id, CancellationToken ct)
    {
        await pins.RemovePinAsync(Tenant, id, ct);
        return NoContent();
    }
}
