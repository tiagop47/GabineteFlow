using System.Security.Claims;
using GabineteFlow.Admin.Core.Abstractions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages.Errors;

public sealed class IndexModel(IPlatformErrorService errorService) : PageModel
{
    public PlatformErrorSummaryDto Summary { get; private set; } = null!;
    public IReadOnlyList<PlatformErrorListItemDto> Errors { get; private set; } = [];
    public PlatformErrorDetailsDto? SelectedError { get; private set; }
    public int TotalCount { get; private set; }
    public int CurrentPage { get; private set; } = 1;
    public int TotalPages => Math.Max(1, (int)Math.Ceiling((double)TotalCount / PageSize));

    [BindProperty(SupportsGet = true)]
    public bool OnlyUnresolved { get; set; } = true;

    [BindProperty(SupportsGet = true)]
    public string? Search { get; set; }

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    [BindProperty(SupportsGet = true)]
    public Guid? DetailId { get; set; }

    public int PageSize { get; } = 20;

    private string Actor => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "PlatformOwner";

    public async Task OnGetAsync(CancellationToken ct)
    {
        CurrentPage = Math.Max(1, PageNumber);
        Summary = await errorService.GetSummaryAsync(ct);
        var (items, total) = await errorService.GetErrorsPagedAsync(
            OnlyUnresolved,
            Search,
            CurrentPage,
            PageSize,
            ct
        );
        Errors = items;
        TotalCount = total;

        if (DetailId.HasValue)
        {
            SelectedError = await errorService.GetByIdAsync(DetailId.Value, ct);
        }
    }

    public async Task<IActionResult> OnPostResolveAsync(Guid id, string? notes, CancellationToken ct)
    {
        await errorService.MarkResolvedAsync(id, Actor, notes, ct);
        TempData["Success"] = "Erro marcado como resolvido com sucesso.";
        return RedirectToPage(
            new
            {
                OnlyUnresolved,
                Search,
                PageNumber,
            }
        );
    }

    public async Task<IActionResult> OnPostReopenAsync(Guid id, CancellationToken ct)
    {
        await errorService.ReopenAsync(id, ct);
        TempData["Success"] = "Erro reaberto para acompanhamento.";
        return RedirectToPage(
            new
            {
                OnlyUnresolved,
                Search,
                PageNumber,
            }
        );
    }

    public async Task<IActionResult> OnPostResolveAllAsync(CancellationToken ct)
    {
        var count = await errorService.MarkAllResolvedAsync(Actor, ct);
        TempData["Success"] = $"{count} erro(s) pendente(s) marcado(s) como resolvido(s).";
        return RedirectToPage(
            new
            {
                OnlyUnresolved,
                Search,
                PageNumber,
            }
        );
    }

    public async Task<IActionResult> OnPostClearResolvedAsync(CancellationToken ct)
    {
        var count = await errorService.ClearResolvedAsync(ct);
        TempData["Success"] = $"{count} erro(s) resolvido(s) eliminado(s) com sucesso.";
        return RedirectToPage(
            new
            {
                OnlyUnresolved,
                Search,
                PageNumber,
            }
        );
    }
}
