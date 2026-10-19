using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages.Metrics;

public sealed class IndexModel(AdminApplicationService applicationService, IAdminRepository repository)
    : PageModel
{
    public const int Days = 30;

    public PlatformGlobalMetricsView Metrics { get; private set; } = null!;

    /// <summary>Daily series of the selected organization, or of the whole platform.</summary>
    public IReadOnlyList<DailyMetricPointView> Series { get; private set; } = [];

    [BindProperty(SupportsGet = true)]
    public Guid? Org { get; set; }

    public OrganizationUsageMetricsView? Selected =>
        Metrics.OrganizationsUsage.FirstOrDefault(o => o.OrganizationId == Org);

    public async Task OnGetAsync(CancellationToken ct)
    {
        Metrics = await applicationService.GetPlatformMetricsAsync(ct);
        if (Selected is null)
            Org = null;
        Series = Org is null
            ? Metrics.RealDailyTelemetry ?? []
            : await repository.GetRealDailyTelemetryPointsAsync(Org, Days, ct);
    }
}
