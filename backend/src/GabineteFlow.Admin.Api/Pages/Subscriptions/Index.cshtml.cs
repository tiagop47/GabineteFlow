using System.Security.Claims;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages.Subscriptions;

public sealed class IndexModel(IAdminRepository repository, AdminApplicationService applicationService)
    : PageModel
{
    public sealed record SubItem(
        OrganizationView Organization,
        Subscription Subscription,
        IReadOnlyList<SubscriptionModule> Modules
    );

    public IReadOnlyList<SubItem> Items { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        var orgs = await repository.ListOrganizationsAsync(ct);
        var list = new List<SubItem>();

        foreach (var org in orgs)
        {
            var sub = await repository.GetSubscriptionByOrganizationAsync(org.Id, ct);
            if (sub is not null)
            {
                var modules = (await repository.ListModulesAsync(sub.Id, ct))
                    .Where(m => m.Scope == ModuleScope.Organization && m.EstablishmentId is null)
                    .ToArray();
                list.Add(new SubItem(org, sub, modules));
            }
        }

        Items = list;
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
