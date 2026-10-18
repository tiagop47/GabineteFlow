using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages.Metrics;

public sealed class IndexModel(AdminApplicationService applicationService) : PageModel
{
    public PlatformGlobalMetricsView Metrics { get; private set; } = null!;

    public async Task OnGetAsync(CancellationToken ct)
    {
        Metrics = await applicationService.GetPlatformMetricsAsync(ct);
    }
}
