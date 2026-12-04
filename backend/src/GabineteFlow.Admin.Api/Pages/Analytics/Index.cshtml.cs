using System.Text.Json;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages.Analytics;

public sealed class IndexModel(
    AdminApplicationService applicationService,
    IAdminRepository repository,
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
    public AnalyticsSummary? Summary { get; private set; }
    public int? ErrorsLast24Hours { get; private set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        if (PeriodDays is not (7 or 14 or 30 or 60))
            PeriodDays = 30;

        Metrics = await applicationService.GetPlatformMetricsAsync(ct);

        if (Selected is null)
            Org = null;

        Series =
            Org is null && Metrics.RealDailyTelemetry is { } telemetry && telemetry.Count >= PeriodDays
                ? telemetry.TakeLast(PeriodDays).ToList()
                : await repository.GetRealDailyTelemetryPointsAsync(Org, PeriodDays, ct);

        BuildChartData();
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

    private void BuildChartData()
    {
        if (Series.Count == 0)
            return;

        var ordered = Series.OrderBy(s => s.Date).ToList();

        var labels = ordered.Select(s => s.Date.ToString("dd/MM")).ToArray();
        LabelsJson = JsonSerializer.Serialize(labels, CamelCase);

        var appointments = ordered.Select(s => (double)s.AppointmentsCount).ToArray();
        var auditActions = ordered.Select(s => (double)s.AuditActionsCount).ToArray();
        var outboxMessages = ordered.Select(s => (double)s.OutboxMessagesCount).ToArray();
        var patientsCreated = ordered.Select(s => (double)s.PatientsCreatedCount).ToArray();
        var cashMovements = ordered.Select(s => (double)s.CashMovementsCount).ToArray();

        ChartsJson = JsonSerializer.Serialize(
            new
            {
                audit = auditActions,
                appointments = appointments,
                outbox = outboxMessages,
                patients = patientsCreated,
                cash = cashMovements,
            },
            CamelCase
        );

        var totalActions = ordered.Sum(s => s.AuditActionsCount);
        var peak = ordered.MaxBy(s => s.AuditActionsCount)!;
        Summary = new AnalyticsSummary(
            totalActions,
            Math.Round(totalActions / (double)ordered.Count, 1),
            peak.AuditActionsCount > 0 ? peak.Date : null,
            peak.AuditActionsCount,
            ComputeWeekOverWeekChange(auditActions)
        );
    }

    private static double? ComputeWeekOverWeekChange(double[] values)
    {
        if (values.Length < 14)
            return null;

        var previousWeek = values[^14..^7].Sum();
        if (previousWeek == 0)
            return null;

        var currentWeek = values[^7..].Sum();
        return Math.Round((currentWeek - previousWeek) / previousWeek * 100, 1);
    }

    public sealed record AnalyticsSummary(
        int TotalActions,
        double AverageDailyActions,
        DateOnly? PeakDay,
        int PeakValue,
        double? WeekOverWeekChange
    );
}
