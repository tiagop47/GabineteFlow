using GabineteFlow.Api.Establishments;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/articles/import-xd")]
[Authorize(Policy = "Clinic")]
[Authorize(Policy = "Admin")]
[RequireModule("XdSync")]
public sealed class ArticleXdImportController(XdArticleImportService service, ClinicContext context)
    : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<XdArticleImportResult>> Import(CancellationToken ct)
    {
        return Ok(await service.ImportAsync(context, ct));
    }
}
