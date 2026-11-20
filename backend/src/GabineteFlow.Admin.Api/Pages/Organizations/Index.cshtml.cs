using System.Security.Claims;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages.Organizations;

public sealed class IndexModel(
    IAdminRepository repository,
    AdminApplicationService applicationService,
    TimeProvider clock
) : PageModel
{
    public sealed record OrgListItem(
        OrganizationView Organization,
        Subscription? Subscription,
        IReadOnlyList<SubscriptionModule> Modules
    );

    public IReadOnlyList<OrgListItem> Items { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        var orgs = await repository.ListOrganizationsAsync(ct);
        var list = new List<OrgListItem>();

        foreach (var org in orgs)
        {
            var sub = await repository.GetSubscriptionByOrganizationAsync(org.Id, ct);
            var modules = sub is not null
                ? (await repository.ListModulesAsync(sub.Id, ct))
                    .Where(m => m.Scope == ModuleScope.Organization && m.EstablishmentId is null)
                    .ToArray()
                : [];
            list.Add(new OrgListItem(org, sub, modules));
        }

        Items = list;
    }

    public async Task<IActionResult> OnPostSuspendAsync(Guid orgId, string? reason, CancellationToken ct)
    {
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "PlatformOwner";
        try
        {
            await applicationService.SuspendSubscriptionAsync(
                actorId,
                orgId,
                new(reason ?? "Suspensão manual pelo administrador da plataforma"),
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
