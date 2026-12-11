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
    TimeProvider clock,
    ITodayQueries? todayQueries = null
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
        var onlineBookingLicensed = ModuleCatalog.IsLicensed(activeModules, ModuleCatalog.OnlineBooking);
        var preIntakeFlags =
            todayQueries is not null && appointments.Count > 0
                ? await todayQueries.GetPreIntakeFlagsAsync(
                    clinicId,
                    appointments.Select(x => x.Id).ToArray(),
                    now,
                    onlineBookingLicensed,
                    ct
                )
                : null;
        var agenda = Summarize(appointments, now, preIntakeFlags);
        var attention = new List<TodayAttentionView>();
        var staff = role is "Admin" or "Reception";

        if (staff && onlineBookingLicensed)
        {
            var pendingCount = todayQueries is not null
                ? await todayQueries.CountPendingOnlineRequestsAsync(clinicId, ct)
                : (await booking.ListPendingAsync(clinicId, ct)).Count;
            if (pendingCount > 0)
                attention.Add(new TodayAttentionView("online-requests", pendingCount));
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
            var issueCount = todayQueries is not null
                ? await todayQueries.CountXdContactIssuesAsync(clinicId, ct)
                : (await clinic.XdContactIssuesAsync(clinicId, ct)).Count;
            if (issueCount > 0)
                attention.Add(new TodayAttentionView("xd-contacts", issueCount));

            // Opened=false is the truthful v1 signal: no float has been declared for today yet.
            var cashStatus = await cash.GetStatusAsync(clinicId, ct);
            if (!cashStatus.Opened)
                attention.Add(new TodayAttentionView("cash-not-open", 1));
        }

        TodayExpiringPacks? expiringPacks = null;
        if (staff && todayQueries is not null)
        {
            expiringPacks = await todayQueries.GetExpiringPacksAsync(
                clinicId,
                now,
                StartOfDay(date.AddDays(8), zone).ToUniversalTime(),
                ct
            );
        }

        return new TodayView(date, workspace.TimeZone, now, agenda, attention, expiringPacks);
    }

    private static TodayAgendaView Summarize(
        IReadOnlyList<AppointmentView> items,
        DateTimeOffset now,
        IReadOnlyDictionary<Guid, TodayPreIntakeFlags>? preIntakeFlags
    )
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
                .Select(item =>
                {
                    var flags =
                        preIntakeFlags is not null && preIntakeFlags.TryGetValue(item.Id, out var value)
                            ? value
                            : null;
                    return new TodayAppointmentView(
                        item.Id,
                        item.PatientName,
                        item.ServiceName,
                        item.PractitionerId,
                        item.PractitionerName,
                        item.StartsAt,
                        item.EndsAt,
                        item.Status,
                        item.Attendance,
                        flags?.HasPreIntake ?? false,
                        flags?.PreIntakePending ?? false
                    );
                })
                .ToArray()
        );
    }

    private static DateTimeOffset StartOfDay(DateOnly date, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }
}
