using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Commercial;
using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Services;

/// <summary>
/// Aggregated view of the clinic day used by the "Hoje" screen. Reuses the agenda, online booking,
/// cash-opening and communications services so the dashboard never invents a parallel source of truth.
/// </summary>
public sealed class TodayService(
    IClinicApplicationService clinic,
    OnlineBookingService booking,
    CashOpeningService cash,
    ICommunicationsService communications,
    TimeProvider clock
)
{
    public async Task<TodayView> GetAsync(
        Guid clinicId,
        string role,
        IReadOnlySet<string> activeModules,
        CancellationToken ct
    )
    {
        var workspace = await clinic.GetWorkspaceAsync(clinicId, ct);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(workspace.TimeZone);
        var now = clock.GetUtcNow();
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var from = StartOfDay(date, zone);
        var to = StartOfDay(date.AddDays(1), zone);

        var appointments = await clinic.ListAppointmentsAsync(
            clinicId,
            from.ToString("O"),
            to.ToString("O"),
            null,
            ct
        );
        var agenda = Summarize(appointments, now);
        var attention = new List<TodayAttentionView>();
        var staff = role is "Admin" or "Reception";

        if (staff && ModuleCatalog.IsLicensed(activeModules, ModuleCatalog.OnlineBooking))
        {
            var pending = await booking.ListPendingAsync(clinicId, ct);
            if (pending.Count > 0)
                attention.Add(new TodayAttentionView("online-requests", pending.Count));
        }

        if (agenda.PendingConfirmation > 0)
            attention.Add(new TodayAttentionView("appointments-to-confirm", agenda.PendingConfirmation));

        if (role == "Admin" && ModuleCatalog.IsLicensed(activeModules, ModuleCatalog.Communications))
        {
            var health = await communications.GetHealthAsync(clinicId, ct);
            // Failed, overdue and unknown messages all need a person; the dashboard does not choose.
            var problems = health.FailedLast24Hours + health.OverdueMessages + health.UnknownMessages;
            if (problems > 0)
                attention.Add(new TodayAttentionView("communication-problems", problems));
        }

        if (staff)
        {
            var issues = await clinic.XdContactIssuesAsync(clinicId, ct);
            if (issues.Count > 0)
                attention.Add(new TodayAttentionView("xd-contacts", issues.Count));

            // Opened=false is the truthful v1 signal: no float has been declared for today yet.
            var cashStatus = await cash.GetStatusAsync(clinicId, ct);
            if (!cashStatus.Opened)
                attention.Add(new TodayAttentionView("cash-not-open", 1));
        }

        return new TodayView(date, workspace.TimeZone, now, agenda, attention);
    }

    private static TodayAgendaView Summarize(IReadOnlyList<AppointmentView> items, DateTimeOffset now)
    {
        var remaining = items.Count(item =>
            item.Status
                is not (
                    AppointmentStatus.Completed
                    or AppointmentStatus.Cancelled
                    or AppointmentStatus.NoShow
                )
            && item.EndsAt > now
        );
        return new TodayAgendaView(
            items.Count,
            items.Count(item => item.Status == AppointmentStatus.Scheduled),
            items.Count(item => item.Status == AppointmentStatus.Confirmed),
            items.Count(item => item.Status == AppointmentStatus.Completed),
            remaining,
            items
                .Select(item => new TodayAppointmentView(
                    item.Id,
                    item.PatientName,
                    item.ServiceName,
                    item.PractitionerId,
                    item.PractitionerName,
                    item.StartsAt,
                    item.EndsAt,
                    item.Status
                ))
                .ToArray()
        );
    }

    private static DateTimeOffset StartOfDay(DateOnly date, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }
}
