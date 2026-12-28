using System.Security.Claims;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Enums;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages.Subscriptions;

public sealed class IndexModel(AdminReadService readService, AdminApplicationService applicationService)
    : PageModel
{
    public sealed record SubItem(
        OrganizationView Organization,
        SubscriptionSummaryView Subscription,
        IReadOnlyList<OrganizationModuleSummaryView> Modules
    );

    public IReadOnlyList<SubItem> Items { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        var all = await readService.ListOrganizationsWithSubscriptionsAsync(ct);
        Items = all.Where(x => x.Subscription is not null)
            .Select(x => new SubItem(x.Organization, x.Subscription!, x.Modules))
            .ToList();
    }

    public async Task<IActionResult> OnPostToggleModuleAsync(
        Guid orgId,
        string moduleCode,
        bool activate,
        CancellationToken ct
    )
    {
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "PlatformOwner";

        try
        {
            if (activate)
            {
                await applicationService.AssignModuleAsync(
                    actorId,
                    orgId,
                    new(moduleCode, ModuleScope.Organization, null),
                    ct
                );
                TempData["Success"] = $"Módulo '{moduleCode}' ativado com sucesso.";
            }
            else
            {
                await applicationService.RevokeModuleAsync(actorId, orgId, moduleCode, null, ct);
                TempData["Success"] = $"Módulo '{moduleCode}' revogado com sucesso.";
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            TempData["Error"] = PageErrors.Report(HttpContext, ex, "Não foi possível alterar o módulo.");
        }

        return RedirectToPage();
    }
}
