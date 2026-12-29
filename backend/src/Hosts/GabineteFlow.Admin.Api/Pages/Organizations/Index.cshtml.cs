using System.Security.Claims;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages.Organizations;

public sealed class IndexModel(
    AdminReadService readService,
    AdminApplicationService applicationService,
    TimeProvider clock
) : PageModel
{
    public IReadOnlyList<OrganizationSubscriptionItemView> Items { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        Items = await readService.ListOrganizationsWithSubscriptionsAsync(ct);
    }

    public async Task<IActionResult> OnPostSuspendAsync(Guid orgId, string? reason, CancellationToken ct)
    {
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "PlatformOwner";
        try
        {
            await applicationService.SuspendSubscriptionAsync(
                actorId,
                orgId,
                new SuspendSubscriptionRequest(reason ?? "Suspensão manual pelo administrador da plataforma"),
                ct
            );
            TempData["Success"] = "Subscrição suspensa com sucesso. Operações bloqueadas.";
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            TempData["Error"] = PageErrors.Report(
                HttpContext,
                ex,
                "Não foi possível suspender a subscrição."
            );
        }

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostReactivateAsync(Guid orgId, CancellationToken ct)
    {
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "PlatformOwner";
        try
        {
            await applicationService.ReactivateSubscriptionAsync(
                actorId,
                orgId,
                clock.GetUtcNow().AddMonths(1),
                ct
            );
            TempData["Success"] = "Subscrição reativada com sucesso para o cliente.";
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            TempData["Error"] = PageErrors.Report(HttpContext, ex, "Não foi possível reativar a subscrição.");
        }

        return RedirectToPage();
    }
}
