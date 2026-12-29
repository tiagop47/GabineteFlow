using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;

namespace GabineteFlow.Application.Services;

/// <summary>
///     Reception board of the clinic's machines. Every status and time comes from the server clock;
///     the next free start reuses the internal slot search, so cleanup and practitioner rules stay identical.
/// </summary>
public sealed class EquipmentBoardService(
    IEquipmentRepository store,
    IWorkspaceCatalogRepository clinicStore,
    ISlotRepository slots,
    AgendaAccessContext scope,
    TimeProvider clock
)
{
    public const int StepMinutes = 5;

    public async Task<EquipmentBoard> GetAsync(
        Guid clinicId,
        string? date,
        Guid? equipmentId,
        CancellationToken ct
    )
    {
        var now = clock.GetUtcNow();
        var workspace = await clinicStore.GetWorkspaceAsync(clinicId, ct);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(workspace.TimeZone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var day = today;
        if (date is not null && !DateOnly.TryParseExact(date, "yyyy-MM-dd", out day))
        {
            throw new DomainException("Indique a data no formato AAAA-MM-DD.");
        }

        var dayStart = LocalMidnight(day, zone);
        var dayEnd = LocalMidnight(day.AddDays(1), zone);
        var data = await store.GetBoardAsync(clinicId, dayStart, dayEnd, equipmentId, ct);
        // The live status always describes "now", even when another day's list is requested.
        var current =
            day == today
                ? data.Sessions
                : (await store.GetBoardAsync(clinicId, now, now.AddTicks(1), equipmentId, ct)).Sessions;
        var practitioners = scope.OwnAgendaOnly
            ? data.PractitionerIds.Where(id => id == scope.PractitionerId).ToArray()
            : data.PractitionerIds.ToArray();
        var from = Align(now > dayStart ? now : dayStart);
        var services = data
            .Machines.Where(machine =>
                machine is { Active: true, InMaintenance: false, ShortestServiceId: not null }
                && from.AddMinutes(machine.ShortestServiceMinutes ?? 0) <= dayEnd
            )
            .Select(machine => machine.ShortestServiceId!.Value)
            .ToArray();
        var firstByService =
            practitioners.Length > 0 && services.Length > 0
                ? await slots.FirstByServiceAsync(
                    clinicId,
                    practitioners,
                    services,
                    from,
                    dayEnd,
                    StepMinutes,
                    ct
                )
                : null;
        var items = new List<EquipmentBoardItem>(data.Machines.Count);
        foreach (var machine in data.Machines)
        {
            NextFree? next = null;
            if (
                machine.ShortestServiceId is Guid service
                && firstByService is not null
                && firstByService.TryGetValue(service, out var first)
            )
            {
                next = new NextFree(first.StartsAt, first.PractitionerId);
            }

            items.Add(Compose(machine, data.Sessions, current, now, next, Identify));
        }

        return new EquipmentBoard(day, workspace.TimeZone, now, items);
    }

    // Employees limited to billed colleagues never receive a colleague's client, appointment or
    // service here: the session stays only as occupation (times, duration, status).
    private bool Identify(EquipmentBoardSessionRow session)
    {
        return !scope.TeamBoardBilledOnly || session.PractitionerId == scope.PractitionerId;
    }

    /// <summary>
    ///     Pure status rule: a session runs in [start, end); cleaning runs in [end, busyUntil).
    ///     Inactive and maintenance win over occupation because no new session can start.
    /// </summary>
    public static EquipmentBoardItem Compose(
        EquipmentBoardMachineRow machine,
        IReadOnlyList<EquipmentBoardSessionRow> daySessions,
        IReadOnlyList<EquipmentBoardSessionRow> currentSessions,
        DateTimeOffset now,
        NextFree? next,
        Func<EquipmentBoardSessionRow, bool> identify
    )
    {
        var occupying = currentSessions
            .Where(x => x.EquipmentId == machine.Id && x.StartsAtUtc <= now && x.BusyUntilUtc > now)
            .ToList();
        var running = occupying.Where(x => x.EndsAtUtc > now).OrderBy(x => x.EndsAtUtc).FirstOrDefault();
        DateTimeOffset? busyUntil = occupying.Count == 0 ? null : occupying.Max(x => x.BusyUntilUtc);
        var status =
            !machine.Active ? EquipmentBoardStatus.Inactive
            : machine.InMaintenance ? EquipmentBoardStatus.Maintenance
            : running is not null ? EquipmentBoardStatus.InSession
            : occupying.Count > 0 ? EquipmentBoardStatus.Cleaning
            : EquipmentBoardStatus.Free;
        var sessions = daySessions
            .Where(x => x.EquipmentId == machine.Id)
            .Select(x =>
            {
                var identified = identify(x);
                return new EquipmentBoardSession(
                    identified ? x.AppointmentId : null,
                    x.StartsAtUtc,
                    x.EndsAtUtc,
                    x.BusyUntilUtc,
                    identified ? x.PatientName : null,
                    identified ? x.ServiceName : null,
                    (int)Math.Round((x.EndsAtUtc - x.StartsAtUtc).TotalMinutes),
                    x.Status
                );
            })
            .ToList();
        var bookable = machine.Active && !machine.InMaintenance && next is not null;
        return new EquipmentBoardItem(
            machine.Id,
            machine.Name,
            machine.ImageUrl,
            machine.Active,
            machine.InMaintenance,
            machine.CleanupMinutes,
            status,
            running?.EndsAtUtc,
            busyUntil,
            bookable ? next!.StartsAtUtc : null,
            bookable ? machine.ShortestServiceId : null,
            bookable ? machine.ShortestServiceName : null,
            bookable ? machine.ShortestServiceMinutes : null,
            bookable ? next!.PractitionerId : null,
            sessions
        );
    }

    private static DateTimeOffset LocalMidnight(DateOnly day, TimeZoneInfo zone)
    {
        return Rules.LocalDayStartUtc(day, zone);
    }

    // Next whole step at or after the instant, in UTC.
    private static DateTimeOffset Align(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        var floor = new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, 0, TimeSpan.Zero);
        var minutes = (StepMinutes - floor.Minute % StepMinutes) % StepMinutes;
        if (minutes == 0 && floor < utc)
        {
            minutes = StepMinutes;
        }

        return floor.AddMinutes(minutes);
    }

    public sealed record NextFree(DateTimeOffset StartsAtUtc, Guid PractitionerId);
}
