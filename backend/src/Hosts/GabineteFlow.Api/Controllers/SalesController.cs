using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/sales")]
[Authorize(Policy = "Clinic")]
public sealed class SalesController(SalesService service, ClinicContext context) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<SaleView>> Create(
        CreateSale request,
        [FromHeader(Name = "Idempotency-Key")] string? key,
        CancellationToken ct
    )
    {
        var created = await service.SellAsync(context, request, key, ct);
        Response.Headers["Idempotency-Replayed"] = created.Replayed.ToString().ToLowerInvariant();
        return created.Replayed ? Ok(created.Sale) : Created($"/api/sales/{created.Sale.Id}", created.Sale);
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<SaleView>>> List(
        [FromQuery] DateOnly date,
        CancellationToken ct
    )
    {
        return Ok(await service.ListSalesAsync(context.ClinicId, date, ct));
    }

    [HttpGet("by-patient/{patientId:guid}")]
    public async Task<ActionResult<IReadOnlyList<SaleView>>> ByPatient(Guid patientId, CancellationToken ct)
    {
        return Ok(await service.ListPatientSalesAsync(context.ClinicId, patientId, ct));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<SaleView>> Get(Guid id, CancellationToken ct)
    {
        return Ok(await service.GetSaleAsync(context.ClinicId, id, ct));
    }

    [HttpGet("by-key/{key}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<SaleView>> ByKey(string key, CancellationToken ct)
    {
        return Ok(await service.GetSaleByKeyAsync(context.ClinicId, key, ct));
    }

    [HttpPost("{id:guid}/void")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<SaleView>> Void(Guid id, VoidSale request, CancellationToken ct)
    {
        return Ok(await service.VoidAsync(context, id, request, ct));
    }
}
