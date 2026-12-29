using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

[ApiController]
[Route("api/articles")]
[Authorize(Policy = "Clinic")]
public sealed class ArticlesController(SalesService service, ClinicContext context) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ArticleView>>> List(CancellationToken ct)
    {
        return Ok(await service.ListArticlesAsync(context.ClinicId, ct));
    }

    [HttpPost]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<ArticleView>> Create(CreateArticle request, CancellationToken ct)
    {
        var result = await service.AddArticleAsync(context, request, ct);
        return Created($"/api/articles/{result.Id}", result);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<ArticleView>> Update(Guid id, UpdateArticle request, CancellationToken ct)
    {
        return Ok(await service.UpdateArticleAsync(context, id, request, ct));
    }

    [HttpPut("{id:guid}/active")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<ArticleView>> SetActive(
        Guid id,
        SetArticleActive request,
        CancellationToken ct
    )
    {
        return Ok(await service.SetArticleActiveAsync(context, id, request, ct));
    }

    [HttpGet("families")]
    public async Task<ActionResult<IReadOnlyList<ArticleFamilyView>>> Families(CancellationToken ct)
    {
        return Ok(await service.ListFamiliesAsync(context.ClinicId, ct));
    }

    [HttpPost("families")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<ArticleFamilyView>> CreateFamily(
        CreateArticleFamily request,
        CancellationToken ct
    )
    {
        var result = await service.AddFamilyAsync(context, request, ct);
        return Created($"/api/articles/families/{result.Id}", result);
    }

    [HttpPut("families/{id:guid}")]
    [Authorize(Policy = "Admin")]
    public async Task<ActionResult<ArticleFamilyView>> UpdateFamily(
        Guid id,
        UpdateArticleFamily request,
        CancellationToken ct
    )
    {
        return Ok(await service.UpdateFamilyAsync(context, id, request, ct));
    }

    [HttpDelete("families/{id:guid}")]
    [Authorize(Policy = "Admin")]
    public async Task<IActionResult> DeactivateFamily(Guid id, CancellationToken ct)
    {
        await service.DeactivateFamilyAsync(context, id, ct);
        return NoContent();
    }
}
