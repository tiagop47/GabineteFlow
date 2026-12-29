using System.Text.Json;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages.Analytics;

public sealed class IndexModel(
    AdminApplicationService applicationService,
    AdminReadService readService,
    IPlatformErrorService errorService,
    ILogger<IndexModel> logger
) : PageModel
{
    private static readonly JsonSerializerOptions CamelCase = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    // ── Bound properties ────────────────────────────────────────────────

    public PlatformGlobalMetricsView Metrics { get; private set; } = null!;

    /// <summary>Daily series of the selected organization, or of the whole platform.</summary>
    public IReadOnlyList<DailyMetricPointView> Series { get; private set; } = [];

    [BindProperty(SupportsGet = true)]
    public Guid? Org { get; set; }

    [BindProperty(SupportsGet = true)]
    public int PeriodDays { get; set; } = 30;

    public OrganizationUsageMetricsView? Selected =>
        Metrics.OrganizationsUsage.FirstOrDefault(o => o.OrganizationId == Org);

    public string ChartsJson { get; private set; } = "{}";
    public string LabelsJson { get; private set; } = "[]";
    public AdminAnalyticsSummary? Summary { get; private set; }
    public int? ErrorsLast24Hours { get; private set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        if (PeriodDays is not (7 or 14 or 30 or 60))
        {
            PeriodDays = 30;
        }

        Metrics = await applicationService.GetPlatformMetricsAsync(ct);

        if (Selected is null)
        {
            Org = null;
        }

        Series =
            Org is null && Metrics.RealDailyTelemetry is { } telemetry && telemetry.Count >= PeriodDays
                ? telemetry.TakeLast(PeriodDays).ToList()
                : await readService.GetDailyTelemetryAsync(Org, PeriodDays, ct);

        if (AdminAnalyticsCalculator.Build(Series) is { } chartData)
        {
            LabelsJson = JsonSerializer.Serialize(chartData.Labels, CamelCase);
            ChartsJson = JsonSerializer.Serialize(
                new
                {
                    audit = chartData.Audit,
                    appointments = chartData.Appointments,
                    outbox = chartData.Outbox,
                    patients = chartData.Patients,
                    cash = chartData.Cash,
                },
                CamelCase
            );
            Summary = chartData.Summary;
        }

        try
        {
            ErrorsLast24Hours = (await errorService.GetSummaryAsync(ct)).Last24HoursCount;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(
                "Platform error summary unavailable. ExceptionType={ExceptionType}",
                ex.GetType().Name
            );
        }
    }
}
