using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Availability;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class EquipmentRepository(ApplicationDbContext db, TimeProvider clock) : IEquipmentRepository
{
    private const string DuplicateName = "Já existe uma máquina com este nome no gabinete.";

    public async Task<IReadOnlyList<EquipmentView>> ListAsync(Guid clinic, CancellationToken ct)
    {
        return await db
            .Equipment.AsNoTracking()
            .Where(x => x.ClinicId == clinic)
            .OrderByDescending(x => x.Active)
            .ThenBy(x => x.Name)
            .Select(x => new EquipmentView(
                x.Id,
                x.Name,
                x.Active,
                x.Version,
                x.Published,
                x.PublicDescription,
                x.InMaintenance,
                x.CleanupMinutes,
                db.Set<OnlineBookingPhoto>()
                    .Any(photo =>
                        photo.ClinicId == clinic
                        && photo.PractitionerId == x.Id
                        && photo.Published
                        && photo.Png != null
                    )
            ))
            .ToListAsync(ct);
    }

    public async Task<EquipmentView> CreateAsync(
        ClinicContext context,
        CreateEquipment request,
        CancellationToken ct
    )
    {
        var entity = new Equipment(
            context.ClinicId,
            request.Name,
            request.Published,
            request.PublicDescription,
            request.InMaintenance,
            request.CleanupMinutes
        );
        db.Equipment.Add(entity);
        Audit(context, "Equipment.Created", entity.Id);
        await SaveAsync(ct);
        return View(entity);
    }

    // Deactivating keeps existing bookings (and their overlap protection) but blocks new ones.
    public async Task<EquipmentView> UpdateAsync(
        ClinicContext context,
        Guid id,
        UpdateEquipment request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AvailabilityRepository.LockEquipmentAsync(db, context.ClinicId, id, ct);
        var entity =
            await db.Equipment.SingleOrDefaultAsync(x => x.ClinicId == context.ClinicId && x.Id == id, ct)
            ?? throw new NotFoundException();
        if (entity.Version != request.Version)
        {
            throw new StaleVersionException();
        }

        var deactivated = entity.Active && !request.Active;
        var previousCleanup = entity.CleanupMinutes;
        entity.Update(
            request.Name,
            request.Active,
            request.PublishedSpecified ? request.Published ?? false : entity.Published,
            request.PublicDescriptionSpecified ? request.PublicDescription : entity.PublicDescription,
            request.InMaintenanceSpecified ? request.InMaintenance ?? false : entity.InMaintenance,
            request.CleanupMinutes
        );
        if (entity.CleanupMinutes != previousCleanup)
        {
            await UpdateAppointmentCleanupAsync(context.ClinicId, id, entity.CleanupMinutes, ct);
        }

        Audit(context, deactivated ? "Equipment.Deactivated" : "Equipment.Updated", id);
        await SaveAsync(ct);
        var hasPublishedPhoto = await db.Set<OnlineBookingPhoto>()
            .AsNoTracking()
            .AnyAsync(
                photo =>
                    photo.ClinicId == context.ClinicId
                    && photo.PractitionerId == id
                    && photo.Published
                    && photo.Png != null,
                ct
            );
        await transaction.CommitAsync(ct);
        return View(entity, hasPublishedPhoto);
    }

    public async Task<EquipmentBoardData> GetBoardAsync(
        Guid clinicId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        Guid? equipmentId,
        CancellationToken ct
    )
    {
        var sessions = OccupiedSessions(clinicId, fromUtc, toUtc, equipmentId);
        var slug = await BookingSlugAsync(clinicId, ct);
        var machines = await BoardMachinesAsync(clinicId, equipmentId, sessions, ct);
        if (equipmentId.HasValue && machines.Count == 0)
        {
            throw new NotFoundException();
        }

        var rows = await SessionRowsAsync(sessions, ct);
        var practitioners = await TeamPractitioners
            .Active(db, clinicId)
            .AsNoTracking()
            .OrderBy(x => x.Id)
            .Select(x => x.Id)
            .ToListAsync(ct);
        return new EquipmentBoardData(BoardMachineRows(machines, slug), rows, practitioners);
    }

    public async Task<IReadOnlyList<EquipmentUtilizationItem>> GetUtilizationAsync(
        Guid clinicId,
        DateOnly fromDate,
        DateOnly toDate,
        DateTimeOffset periodStartUtc,
        DateTimeOffset periodEndUtc,
        DateTimeOffset nowUtc,
        IReadOnlyList<Guid>? publicEquipmentIds,
        CancellationToken ct
    )
    {
        var equipmentQuery = db.Equipment.AsNoTracking().Where(x => x.ClinicId == clinicId);
        if (publicEquipmentIds is not null)
        {
            equipmentQuery = equipmentQuery.Where(x =>
                x.Active && x.Published && publicEquipmentIds.Contains(x.Id)
            );
        }

        var equipment = await equipmentQuery
            .OrderBy(x => x.Name)
            .Select(x => new
            {
                x.Id,
                x.Name,
                x.Active,
                x.InMaintenance,
                x.Published,
                x.PublicDescription,
                x.CleanupMinutes,
                x.Version,
            })
            .ToListAsync(ct);
        var bookedQuery = db
            .Appointments.AsNoTracking()
            .Where(x =>
                x.ClinicId == clinicId
                && x.EquipmentId != null
                && x.StartsAt >= periodStartUtc
                && x.StartsAt < periodEndUtc
                && !x.PendingApproval
                && (
                    x.Status == AppointmentStatus.Scheduled
                    || x.Status == AppointmentStatus.Confirmed
                    || x.Status == AppointmentStatus.Completed
                )
            );
        if (publicEquipmentIds is not null)
        {
            bookedQuery = bookedQuery.Where(x => equipmentQuery.Any(e => e.Id == x.EquipmentId));
        }

        var portalCutoff = publicEquipmentIds is null ? (DateTimeOffset?)null : periodEndUtc;
        var bookedByEquipment = await bookedQuery
            .GroupBy(x => x.EquipmentId!.Value)
            .Select(g => new BookedAggregate(
                g.Key,
                g.Count(),
                g.Count(b => b.Status == AppointmentStatus.Completed),
                g.Sum(b =>
                    (
                        (
                            portalCutoff.HasValue && b.EndsAt > portalCutoff.Value
                                ? portalCutoff.Value
                                : b.EndsAt
                        ) - b.StartsAt
                    ).TotalMinutes
                )
            ))
            .ToDictionaryAsync(x => x.EquipmentId, ct);
        // Portal queries never aggregate future appointments; only staff reports look ahead.
        var futureByEquipment = publicEquipmentIds is null
            ? await db
                .Appointments.AsNoTracking()
                .Where(x =>
                    x.ClinicId == clinicId
                    && x.EquipmentId != null
                    && x.StartsAt >= nowUtc
                    && !x.PendingApproval
                    && (x.Status == AppointmentStatus.Scheduled || x.Status == AppointmentStatus.Confirmed)
                )
                .GroupBy(x => x.EquipmentId!.Value)
                .Select(g => new FutureAggregate(g.Key, g.Count(), g.Min(f => f.StartsAt)))
                .ToDictionaryAsync(x => x.EquipmentId, ct)
            : new Dictionary<Guid, FutureAggregate>();
        var availableMinutes = await AvailableMinutesAsync(clinicId, fromDate, toDate, portalCutoff, ct);
        var availableHours = Math.Round(availableMinutes / 60.0, 1);
        var hasAvailability = (portalCutoff is null ? availableHours : availableMinutes) > 0;
        return equipment
            .Select(x =>
            {
                bookedByEquipment.TryGetValue(x.Id, out var booked);
                var bookedMinutes = booked?.BookedMinutes ?? 0;
                futureByEquipment.TryGetValue(x.Id, out var upcoming);
                return new EquipmentUtilizationItem(
                    x.Id,
                    x.Name,
                    x.Active,
                    x.InMaintenance,
                    x.Published,
                    x.PublicDescription,
                    x.Version,
                    booked?.CompletedCount ?? 0,
                    booked?.BookedCount ?? 0,
                    Math.Round(bookedMinutes / 60.0, 1),
                    availableHours,
                    hasAvailability ? Math.Round(bookedMinutes / availableMinutes * 100.0, 1) : null,
                    upcoming?.NextStartsAt,
                    upcoming?.UpcomingCount ?? 0,
                    x.CleanupMinutes
                );
            })
            .ToList();
    }

    private async Task UpdateAppointmentCleanupAsync(
        Guid clinicId,
        Guid equipmentId,
        int cleanupMinutes,
        CancellationToken ct
    )
    {
        var now = clock.GetUtcNow();
        try
        {
            await db
                .Appointments.Where(x =>
                    x.ClinicId == clinicId
                    && x.EquipmentId == equipmentId
                    && !x.PendingApproval
                    && x.EndsAt > now
                    && x.Status != AppointmentStatus.Cancelled
                    && x.Status != AppointmentStatus.NoShow
                )
                .ExecuteUpdateAsync(
                    set =>
                        set.SetProperty(
                            x => x.EquipmentBusyUntilUtc,
                            x => x.EndsAt.AddMinutes(cleanupMinutes)
                        ),
                    ct
                );
        }
        catch (PostgresException ex)
            when (ex.SqlState == PostgresErrorCodes.ExclusionViolation
                && ex.ConstraintName == "appointment_equipment_overlap"
            )
        {
            throw new ConflictException(
                "A nova limpeza sobrepõe-se a marcações já existentes: reduza a duração da limpeza ou reagende as sessões afetadas."
            );
        }
    }

    // The occupancy check constraint requires a busy-until value for every machine session.
    private IQueryable<Appointment> OccupiedSessions(
        Guid clinicId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        Guid? equipmentId
    )
    {
        var sessions = db
            .Appointments.AsNoTracking()
            .Where(x =>
                x.ClinicId == clinicId
                && x.EquipmentId != null
                && !x.PendingApproval
                && (
                    x.Status == AppointmentStatus.Scheduled
                    || x.Status == AppointmentStatus.Confirmed
                    || x.Status == AppointmentStatus.Completed
                )
                && x.StartsAt < toUtc
                && x.EquipmentBusyUntilUtc > fromUtc
            );
        return equipmentId is Guid only ? sessions.Where(x => x.EquipmentId == only) : sessions;
    }

    private async Task<string?> BookingSlugAsync(Guid clinicId, CancellationToken ct)
    {
        return await db
            .OnlineBookingSettings.AsNoTracking()
            .Where(x => x.ClinicId == clinicId)
            .Select(x => x.Slug)
            .SingleOrDefaultAsync(ct);
    }

    private async Task<List<BoardMachineProjection>> BoardMachinesAsync(
        Guid clinicId,
        Guid? equipmentId,
        IQueryable<Appointment> sessions,
        CancellationToken ct
    )
    {
        var rows = await db
            .Equipment.AsNoTracking()
            .Where(x =>
                x.ClinicId == clinicId
                && (equipmentId == null || x.Id == equipmentId)
                && (x.Active || equipmentId != null || sessions.Any(a => a.EquipmentId == x.Id))
            )
            .OrderByDescending(x => x.Active)
            .ThenBy(x => x.Name)
            .ThenBy(x => x.Id)
            .Select(x => new
            {
                x.Id,
                x.Name,
                x.Active,
                x.InMaintenance,
                x.CleanupMinutes,
                // Staff cannot read the admin photo route; the public image is shown only while published.
                PublicPhoto = x.Active
                    && x.Published
                    && db.Set<OnlineBookingPhoto>()
                        .Any(photo =>
                            photo.ClinicId == clinicId
                            && photo.PractitionerId == x.Id
                            && photo.Published
                            && photo.Png != null
                        ),
                Shortest = db
                    .Services.Where(s => s.ClinicId == clinicId && s.Active && s.EquipmentId == x.Id)
                    .OrderBy(s => s.DurationMinutes)
                    .ThenBy(s => s.Name)
                    .ThenBy(s => s.Id)
                    .Select(s => new
                    {
                        s.Id,
                        s.Name,
                        s.DurationMinutes,
                    })
                    .FirstOrDefault(),
            })
            .ToListAsync(ct);
        return rows.Select(x => new BoardMachineProjection(
                x.Id,
                x.Name,
                x.Active,
                x.InMaintenance,
                x.CleanupMinutes,
                x.PublicPhoto,
                x.Shortest is null
                    ? null
                    : new BoardShortestService(x.Shortest.Id, x.Shortest.Name, x.Shortest.DurationMinutes)
            ))
            .ToList();
    }

    private static async Task<List<EquipmentBoardSessionRow>> SessionRowsAsync(
        IQueryable<Appointment> sessions,
        CancellationToken ct
    )
    {
        return await sessions
            .OrderBy(x => x.StartsAt)
            .ThenBy(x => x.Id)
            .Select(x => new EquipmentBoardSessionRow(
                x.Id,
                x.EquipmentId!.Value,
                x.PractitionerId,
                x.StartsAt,
                x.EndsAt,
                x.EquipmentBusyUntilUtc ?? x.EndsAt,
                x.Patient.Name,
                x.ServiceName,
                x.Status
            ))
            .ToListAsync(ct);
    }

    private static List<EquipmentBoardMachineRow> BoardMachineRows(
        List<BoardMachineProjection> machines,
        string? slug
    )
    {
        return machines
            .Select(x => new EquipmentBoardMachineRow(
                x.Id,
                x.Name,
                x.Active,
                x.InMaintenance,
                x.CleanupMinutes,
                x.PublicPhoto && slug is not null
                    ? $"/api/public/booking/{Uri.EscapeDataString(slug)}/images/{x.Id}"
                    : null,
                x.Shortest?.Id,
                x.Shortest?.Name,
                x.Shortest?.DurationMinutes
            ))
            .ToList();
    }

    private static EquipmentView View(Equipment entity, bool hasPublishedPhoto = false)
    {
        return new EquipmentView(
            entity.Id,
            entity.Name,
            entity.Active,
            entity.Version,
            entity.Published,
            entity.PublicDescription,
            entity.InMaintenance,
            entity.CleanupMinutes,
            hasPublishedPhoto
        );
    }

    // Union of the clinic's enforced weekly windows per local day, so overlapping
    // practitioners never inflate the hours a machine could physically be used.
    private async Task<double> AvailableMinutesAsync(
        Guid clinicId,
        DateOnly fromDate,
        DateOnly toDate,
        DateTimeOffset? throughUtc,
        CancellationToken ct
    )
    {
        var clinicZone = await db
            .Clinics.AsNoTracking()
            .Where(x => x.Id == clinicId)
            .Select(x => x.TimeZone)
            .SingleAsync(ct);
        var clinicTz = TimeZoneInfo.FindSystemTimeZoneById(clinicZone);
        var rows = await (
            from availability in db.PractitionerAvailability.AsNoTracking()
            join practitioner in db.Practitioners.AsNoTracking()
                on new { availability.ClinicId, Id = availability.PractitionerId } equals new
                {
                    practitioner.ClinicId,
                    practitioner.Id,
                }
            where availability.ClinicId == clinicId && practitioner.Active && availability.Enforced
            select new
            {
                availability.TimeZone,
                availability.WindowsJson,
                availability.ClosedDatesJson,
            }
        ).ToListAsync(ct);
        var schedules = rows.Select(x => new ScheduleWindows(
                TimeZoneInfo.FindSystemTimeZoneById(x.TimeZone),
                JsonSerializer.Deserialize<WeeklyWindow[]>(x.WindowsJson) ?? [],
                JsonSerializer.Deserialize<DateOnly[]>(x.ClosedDatesJson)?.ToHashSet() ?? []
            ))
            .ToList();
        if (schedules.Count == 0 || toDate < fromDate)
        {
            return 0;
        }

        var total = 0.0;
        for (var day = fromDate; day <= toDate; day = day.AddDays(1))
        {
            total += WindowMinutesForDay(day, clinicTz, schedules, throughUtc);
        }

        return total;
    }

    // Union of the clinic's enforced weekly windows for one local day. Each schedule zone is
    // split into constant-offset UTC segments first, so a repeated fall-back hour contributes
    // its real elapsed time twice instead of collapsing onto the earliest instant, and a
    // spring-forward gap contributes nothing for the nonexistent local hour.
    internal static double WindowMinutesForDay(
        DateOnly day,
        TimeZoneInfo clinicZone,
        IReadOnlyList<ScheduleWindows> schedules,
        DateTimeOffset? throughUtc
    )
    {
        var midnight = day.ToDateTime(TimeOnly.MinValue);
        var dayStart = LocalToUtc(midnight, clinicZone);
        var dayEnd = LocalToUtc(day.AddDays(1).ToDateTime(TimeOnly.MinValue), clinicZone);
        if (throughUtc is { } cutoff && cutoff < dayEnd)
        {
            dayEnd = cutoff;
        }

        var intervals = new List<(DateTimeOffset Start, DateTimeOffset End)>();
        var segmentCache =
            new Dictionary<
                string,
                IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End, TimeSpan Offset)>
            >();
        foreach (var schedule in schedules)
        {
            if (!segmentCache.TryGetValue(schedule.Zone.Id, out var segments))
            {
                segmentCache[schedule.Zone.Id] = segments = ConstantOffsetSegments(
                    dayStart,
                    dayEnd,
                    schedule.Zone
                );
            }

            foreach (var (segStart, segEnd, offset) in segments)
            {
                var localStart = segStart.ToOffset(offset).DateTime;
                var localEnd = segEnd.ToOffset(offset).DateTime;
                for (
                    var localDate = DateOnly.FromDateTime(localStart);
                    localDate <= DateOnly.FromDateTime(localEnd.AddTicks(-1));
                    localDate = localDate.AddDays(1)
                )
                {
                    if (schedule.Closed.Contains(localDate))
                    {
                        continue;
                    }

                    foreach (
                        var window in schedule.Windows.Where(w => w.DayOfWeek == (int)localDate.DayOfWeek)
                    )
                    {
                        var winStart = localDate.ToDateTime(TimeOnly.MinValue).AddMinutes(window.StartMinute);
                        var winEnd = localDate.ToDateTime(TimeOnly.MinValue).AddMinutes(window.EndMinute);
                        var clippedStart = winStart > localStart ? winStart : localStart;
                        var clippedEnd = winEnd < localEnd ? winEnd : localEnd;
                        if (clippedEnd > clippedStart)
                        {
                            intervals.Add(
                                (
                                    new DateTimeOffset(
                                        DateTime.SpecifyKind(clippedStart - offset, DateTimeKind.Utc),
                                        TimeSpan.Zero
                                    ),
                                    new DateTimeOffset(
                                        DateTime.SpecifyKind(clippedEnd - offset, DateTimeKind.Utc),
                                        TimeSpan.Zero
                                    )
                                )
                            );
                        }
                    }
                }
            }
        }

        return UnionMinutes(intervals);
    }

    // Splits [start, end) into maximal UTC intervals over which zone.GetUtcOffset is constant.
    // Probes one hour at a time and, when the offset changes, binary-searches the exact tick of
    // the transition, so repeated and skipped local hours are handled with tick precision. A
    // normal day yields a single segment instead of one per probe.
    internal static IReadOnlyList<(
        DateTimeOffset Start,
        DateTimeOffset End,
        TimeSpan Offset
    )> ConstantOffsetSegments(DateTimeOffset start, DateTimeOffset end, TimeZoneInfo zone)
    {
        var segments = new List<(DateTimeOffset Start, DateTimeOffset End, TimeSpan Offset)>();
        var segmentStart = start;
        var probe = start;
        var offset = zone.GetUtcOffset(start);
        while (probe < end)
        {
            var next = probe.AddHours(1) < end ? probe.AddHours(1) : end;
            if (zone.GetUtcOffset(next) == offset)
            {
                probe = next;
                continue;
            }

            var lo = probe;
            var hi = next;
            while (hi - lo > TimeSpan.FromTicks(1))
            {
                var mid = lo + (hi - lo) / 2;
                if (zone.GetUtcOffset(mid) == offset)
                {
                    lo = mid;
                }
                else
                {
                    hi = mid;
                }
            }

            segments.Add((segmentStart, hi, offset));
            segmentStart = hi;
            probe = hi;
            offset = zone.GetUtcOffset(probe);
        }

        if (segmentStart < end)
        {
            segments.Add((segmentStart, end, offset));
        }

        return segments;
    }

    // Civil-day boundaries can land inside a DST gap (e.g. a midnight that does not exist on a
    // spring-forward day): ConvertTimeToUtc throws for nonexistent local times, so step forward
    // to the first valid minute. Ambiguous (repeated) times resolve to the earliest instant,
    // matching Rules.LocalDayStart, instead of the standard-time reading ConvertTimeToUtc would
    // pick. Weekly windows never go through here: WindowMinutesForDay clips them in local wall
    // time inside each constant-offset segment instead.
    internal static DateTimeOffset LocalToUtc(DateTime local, TimeZoneInfo zone)
    {
        for (var i = 0; zone.IsInvalidTime(local) && i < 4320; i++)
        {
            local = local.AddMinutes(1);
        }

        var offset = zone.IsAmbiguousTime(local)
            ? zone.GetAmbiguousTimeOffsets(local).Max()
            : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    private static double UnionMinutes(List<(DateTimeOffset Start, DateTimeOffset End)> intervals)
    {
        if (intervals.Count == 0)
        {
            return 0;
        }

        var ordered = intervals.OrderBy(x => x.Start).ToList();
        var minutes = 0.0;
        var (start, end) = ordered[0];
        foreach (var next in ordered.Skip(1))
        {
            if (next.Start <= end)
            {
                if (next.End > end)
                {
                    end = next.End;
                }

                continue;
            }

            minutes += (end - start).TotalMinutes;
            (start, end) = next;
        }

        return minutes + (end - start).TotalMinutes;
    }

    private void Audit(ClinicContext context, string action, Guid resource)
    {
        db.AuditEntries.Add(
            new AuditEntry(context.ClinicId, context.ActorId, action, resource, clock.GetUtcNow())
        );
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" })
        {
            throw new ConflictException(DuplicateName);
        }
    }

    private sealed record BoardMachineProjection(
        Guid Id,
        string Name,
        bool Active,
        bool InMaintenance,
        int CleanupMinutes,
        bool PublicPhoto,
        BoardShortestService? Shortest
    );

    private sealed record BoardShortestService(Guid Id, string Name, int DurationMinutes);

    private sealed record BookedAggregate(
        Guid EquipmentId,
        int BookedCount,
        int CompletedCount,
        double BookedMinutes
    );

    private sealed record FutureAggregate(Guid EquipmentId, int UpcomingCount, DateTimeOffset NextStartsAt);

    internal sealed record ScheduleWindows(
        TimeZoneInfo Zone,
        IReadOnlyList<WeeklyWindow> Windows,
        HashSet<DateOnly> Closed
    );
}
