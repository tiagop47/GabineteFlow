using GabineteFlow.Admin.Core.Dtos;

namespace GabineteFlow.Admin.Core.Services;

public sealed record AdminAnalyticsSummary(
    int TotalActions,
    double AverageDailyActions,
    DateOnly? PeakDay,
    int PeakValue,
    double? WeekOverWeekChange
);

public sealed record AdminAnalyticsChartData(
    string[] Labels,
    double[] Audit,
    double[] Appointments,
    double[] Outbox,
    double[] Patients,
    double[] Cash,
    AdminAnalyticsSummary Summary
);

/// <summary>Pure analytics aggregation and week-over-week calculation extracted from Razor PageModels (SRP).</summary>
public static class AdminAnalyticsCalculator
{
    public static AdminAnalyticsChartData? Build(IReadOnlyList<DailyMetricPointView> series)
    {
        if (series.Count == 0)
        {
            return null;
        }

        var ordered = series.OrderBy(s => s.Date).ToList();
        var labels = ordered.Select(s => s.Date.ToString("dd/MM")).ToArray();
        var appointments = ordered.Select(s => (double)s.AppointmentsCount).ToArray();
        var audit = ordered.Select(s => (double)s.AuditActionsCount).ToArray();
        var outbox = ordered.Select(s => (double)s.OutboxMessagesCount).ToArray();
        var patients = ordered.Select(s => (double)s.PatientsCreatedCount).ToArray();
        var cash = ordered.Select(s => (double)s.CashMovementsCount).ToArray();

        var totalActions = ordered.Sum(s => s.AuditActionsCount);
        var peak = ordered.MaxBy(s => s.AuditActionsCount)!;
        var summary = new AdminAnalyticsSummary(
            totalActions,
            Math.Round(totalActions / (double)ordered.Count, 1),
            peak.AuditActionsCount > 0 ? peak.Date : null,
            peak.AuditActionsCount,
            ComputeWeekOverWeekChange(audit)
        );

        return new AdminAnalyticsChartData(labels, audit, appointments, outbox, patients, cash, summary);
    }

    public static double? ComputeWeekOverWeekChange(double[] values)
    {
        if (values.Length < 14)
        {
            return null;
        }

        var previousWeek = values[^14..^7].Sum();
        if (previousWeek == 0)
        {
            return null;
        }

        var currentWeek = values[^7..].Sum();
        return Math.Round((currentWeek - previousWeek) / previousWeek * 100, 1);
    }
}
