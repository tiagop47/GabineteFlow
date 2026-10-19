using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using System.Text.Json;

namespace GabineteFlow.Admin.Api.Pages.Analytics;

public sealed class IndexModel(AdminApplicationService applicationService, IAdminRepository repository)
    : PageModel
{
    private static readonly JsonSerializerOptions CamelCase = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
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

    // ── Pre-serialized JSON for Chart.js ────────────────────────────────

    public string ChartsJson { get; private set; } = "{}";
    public string SeriesJson { get; private set; } = "{}";
    public string RegressionJson { get; private set; } = "{}";
    public string LabelsJson { get; private set; } = "[]";
    public string SummaryJson { get; private set; } = "{}";

    // ── Computed analytics ──────────────────────────────────────────────

    public AnalyticsSummary Summary { get; private set; } = new(
        TotalRequests: 0,
        AvgDailyRequests: 0,
        PeakDay: DateOnly.FromDateTime(DateTime.UtcNow),
        PeakValue: 0,
        TrendDirection: "Estável",
        WeekOverWeekChange: 0,
        EfficiencyScore: 100
    );

    public int VpsEfficiencyScore => Summary.EfficiencyScore;

    // ── OnGet ───────────────────────────────────────────────────────────

    public async Task OnGetAsync(CancellationToken ct)
    {
        if (PeriodDays is not (7 or 14 or 30 or 60))
            PeriodDays = 30;

        Metrics = await applicationService.GetPlatformMetricsAsync(ct);

        if (Selected is null)
            Org = null;

        Series = Org is null
            ? (Metrics.RealDailyTelemetry ?? [])
            : await repository.GetRealDailyTelemetryPointsAsync(Org, Math.Max(PeriodDays, 30), ct);

        if (Series.Count > PeriodDays)
        {
            Series = Series.TakeLast(PeriodDays).ToList();
        }

        BuildChartData();
    }

    // ── Chart data computation ──────────────────────────────────────────

    private void BuildChartData()
    {
        if (Series.Count == 0)
        {
            SummaryJson = JsonSerializer.Serialize(Summary, CamelCase);
            return;
        }

        // Ensure chronological order
        var ordered = Series.OrderBy(s => s.Date).ToList();

        var labels = ordered.Select(s => s.Date.ToString("dd/MM")).ToArray();
        LabelsJson = JsonSerializer.Serialize(labels, CamelCase);

        // Extract metric arrays
        var appointments = ordered.Select(s => (double)s.AppointmentsCount).ToArray();
        var auditActions = ordered.Select(s => (double)s.AuditActionsCount).ToArray();
        var outboxMessages = ordered.Select(s => (double)s.OutboxMessagesCount).ToArray();
        var patientsCreated = ordered.Select(s => (double)s.PatientsCreatedCount).ToArray();
        var cashMovements = ordered.Select(s => (double)s.CashMovementsCount).ToArray();

        // Compute regressions
        var regAppointments = ComputeRegression(appointments);
        var regAuditActions = ComputeRegression(auditActions);
        var regOutbox = ComputeRegression(outboxMessages);
        var regPatients = ComputeRegression(patientsCreated);
        var regCash = ComputeRegression(cashMovements);

        // ChartsJson matches exactly what frontend javascript expects
        ChartsJson = JsonSerializer.Serialize(new
        {
            audit = auditActions,
            appointments = appointments,
            outbox = outboxMessages,
            patients = patientsCreated,
            cash = cashMovements
        }, CamelCase);

        // Serialize series values with regression fitted arrays
        SeriesJson = JsonSerializer.Serialize(new
        {
            appointments = new { values = appointments, regression = regAppointments.FittedValues, slope = regAppointments.Slope, rSquared = regAppointments.RSquared },
            auditActions = new { values = auditActions, regression = regAuditActions.FittedValues, slope = regAuditActions.Slope, rSquared = regAuditActions.RSquared },
            outboxMessages = new { values = outboxMessages, regression = regOutbox.FittedValues, slope = regOutbox.Slope, rSquared = regOutbox.RSquared },
            patientsCreated = new { values = patientsCreated, regression = regPatients.FittedValues, slope = regPatients.Slope, rSquared = regPatients.RSquared },
            cashMovements = new { values = cashMovements, regression = regCash.FittedValues, slope = regCash.Slope, rSquared = regCash.RSquared }
        }, CamelCase);

        RegressionJson = JsonSerializer.Serialize(new
        {
            appointments = new { slope = regAppointments.Slope, intercept = regAppointments.Intercept, rSquared = regAppointments.RSquared, fitted = regAppointments.FittedValues },
            auditActions = new { slope = regAuditActions.Slope, intercept = regAuditActions.Intercept, rSquared = regAuditActions.RSquared, fitted = regAuditActions.FittedValues },
            outboxMessages = new { slope = regOutbox.Slope, intercept = regOutbox.Intercept, rSquared = regOutbox.RSquared, fitted = regOutbox.FittedValues },
            patientsCreated = new { slope = regPatients.Slope, intercept = regPatients.Intercept, rSquared = regPatients.RSquared, fitted = regPatients.FittedValues },
            cashMovements = new { slope = regCash.Slope, intercept = regCash.Intercept, rSquared = regCash.RSquared, fitted = regCash.FittedValues }
        }, CamelCase);

        // Summary stats (audit actions ≈ API requests / VPS load proxy)
        var totalRequests = (int)auditActions.Sum();
        var avgDaily = auditActions.Length > 0 ? totalRequests / (double)auditActions.Length : 0;
        var peakIndex = Array.IndexOf(auditActions, auditActions.Max());
        var peakDate = ordered[peakIndex].Date;
        var peakValue = (int)auditActions[peakIndex];

        var trendDirection = regAuditActions.Slope switch
        {
            > 0.5 => "Up",
            < -0.5 => "Down",
            _ => "Estável"
        };

        var weekOverWeekChange = ComputeWeekOverWeekChange(auditActions);
        var efficiencyScore = ComputeEfficiencyScore(auditActions);

        Summary = new AnalyticsSummary(
            TotalRequests: totalRequests,
            AvgDailyRequests: Math.Round(avgDaily, 1),
            PeakDay: peakDate,
            PeakValue: peakValue,
            TrendDirection: trendDirection,
            WeekOverWeekChange: Math.Round(weekOverWeekChange, 1),
            EfficiencyScore: efficiencyScore
        );

        SummaryJson = JsonSerializer.Serialize(Summary, CamelCase);
    }

    // ── Linear regression (ordinary least squares) ──────────────────────

    private static RegressionResult ComputeRegression(double[] values)
    {
        var n = values.Length;
        if (n == 0)
            return new RegressionResult(0, 0, 0, []);

        // x values: 0, 1, 2, ..., n-1
        double sumX = 0, sumY = 0, sumXy = 0, sumX2 = 0;
        for (var i = 0; i < n; i++)
        {
            sumX += i;
            sumY += values[i];
            sumXy += i * values[i];
            sumX2 += (double)i * i;
        }

        var denom = n * sumX2 - sumX * sumX;
        double slope, intercept;

        if (Math.Abs(denom) < 1e-10)
        {
            slope = 0;
            intercept = sumY / n;
        }
        else
        {
            slope = (n * sumXy - sumX * sumY) / denom;
            intercept = (sumY - slope * sumX) / n;
        }

        // Fitted values and R²
        var fitted = new double[n];
        var mean = sumY / n;
        double ssTot = 0, ssRes = 0;

        for (var i = 0; i < n; i++)
        {
            fitted[i] = Math.Round(slope * i + intercept, 2);
            ssRes += (values[i] - fitted[i]) * (values[i] - fitted[i]);
            ssTot += (values[i] - mean) * (values[i] - mean);
        }

        var rSquared = ssTot > 0 ? Math.Round(1 - ssRes / ssTot, 4) : 0;

        return new RegressionResult(
            Slope: Math.Round(slope, 4),
            Intercept: Math.Round(intercept, 4),
            RSquared: Math.Max(0, rSquared),
            FittedValues: fitted
        );
    }

    // ── Week-over-week % change ─────────────────────────────────────────

    private static double ComputeWeekOverWeekChange(double[] values)
    {
        if (values.Length < 14)
        {
            if (values.Length >= 4)
            {
                var half = values.Length / 2;
                var secondHalf = values[half..].Sum();
                var firstHalf = values[..half].Sum();
                if (firstHalf == 0) return secondHalf > 0 ? 100 : 0;
                return (secondHalf - firstHalf) / firstHalf * 100;
            }
            return 0;
        }

        var currentWeek = values[^7..].Sum();
        var previousWeek = values[^14..^7].Sum();

        if (previousWeek == 0)
            return currentWeek > 0 ? 100 : 0;

        return (currentWeek - previousWeek) / previousWeek * 100;
    }

    // ── VPS efficiency score ────────────────────────────────────────────

    private static int ComputeEfficiencyScore(double[] values)
    {
        if (values.Length == 0)
            return 0;

        var mean = values.Average();
        if (mean < 1e-10)
            return 0;

        var variance = values.Sum(v => (v - mean) * (v - mean)) / values.Length;
        var stdDev = Math.Sqrt(variance);
        var cv = stdDev / mean; // coefficient of variation

        var score = 100.0 - cv * 100.0;
        return (int)Math.Clamp(Math.Round(score), 0, 100);
    }

    // ── Nested records ──────────────────────────────────────────────────

    public sealed record AnalyticsSummary(
        int TotalRequests,
        double AvgDailyRequests,
        DateOnly PeakDay,
        int PeakValue,
        string TrendDirection,
        double WeekOverWeekChange,
        int EfficiencyScore
    )
    {
        public DateOnly PeakDate => PeakDay;
    }

    public sealed record RegressionResult(
        double Slope,
        double Intercept,
        double RSquared,
        double[] FittedValues
    );
}
