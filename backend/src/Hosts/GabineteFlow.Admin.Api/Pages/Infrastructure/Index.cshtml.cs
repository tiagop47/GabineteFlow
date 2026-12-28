using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages.Infrastructure;

public sealed class IndexModel(IDockerTelemetryService dockerTelemetryService) : PageModel
{
    public VpsHostResourceMetricView Vps { get; private set; } = null!;

    public async Task OnGetAsync(CancellationToken ct)
    {
        Vps = await dockerTelemetryService.GetVpsHostAndDockerMetricsAsync(ct);
    }
}
