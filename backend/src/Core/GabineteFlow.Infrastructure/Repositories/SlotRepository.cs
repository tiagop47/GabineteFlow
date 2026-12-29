using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Availability;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class SlotRepository(ApplicationDbContext db, AgendaAccessContext scope) : ISlotRepository
{
    private static readonly AppointmentStatus[] BookedStatuses =
    [
        AppointmentStatus.Scheduled,
        AppointmentStatus.Confirmed,
        AppointmentStatus.Completed,
    ];

    public async Task<SlotSearchResult> SearchAsync(
        Guid clinic,
        Guid practitionerId,
        Guid serviceId,
        DateTimeOffset from,
        DateTimeOffset to,
        int stepMinutes,
        CancellationToken ct
    )
    {
        return (await SearchManyAsync(clinic, [practitionerId], serviceId, from, to, stepMinutes, ct))[
            practitionerId
        ];
    }

    public async Task<SlotSearchResult> SearchForAppointmentAsync(
        Guid clinic,
        Appointment appointment,
        DateTimeOffset from,
        DateTimeOffset to,
        int stepMinutes,
        CancellationToken ct
    )
    {
        return (
            await SearchManyAsync(
                clinic,
                [appointment.PractitionerId],
                appointment.ServiceId,
                from,
                to,
                stepMinutes,
                ct,
                appointment.BlocksPractitioner
            )
        )[appointment.PractitionerId];
    }

    public Task<IReadOnlyDictionary<Guid, SlotSearchResult>> SearchManyAsync(
        Guid clinic,
        IReadOnlyList<Guid> practitionerIds,
        Guid serviceId,
        DateTimeOffset from,
        DateTimeOffset to,
        int stepMinutes,
        CancellationToken ct
    )
    {
        return SearchManyAsync(clinic, practitionerIds, serviceId, from, to, stepMinutes, ct, null);
    }

    public async Task<IReadOnlyDictionary<Guid, AvailableSlot>> FirstByServiceAsync(
        Guid clinic,
        IReadOnlyList<Guid> practitionerIds,
        IReadOnlyList<Guid> serviceIds,
        DateTimeOffset from,
        DateTimeOffset to,
        int stepMinutes,
        CancellationToken ct,
        bool withinSingleClinicDay = false
    )
    {
        EnsureValidSearch(from, to, stepMinutes);
        var ids = practitionerIds.Distinct().Order().ToArray();
        var result = new Dictionary<Guid, AvailableSlot>();
        if (ids.Length == 0 || serviceIds.Count == 0)
        {
            return result;
        }

        var searches = await LoadSearchesAsync(
            clinic,
            ids,
            serviceIds.Distinct().ToArray(),
            from,
            to,
            stepMinutes,
            ct,
            null
        );
        foreach (var (serviceId, search) in searches)
        {
            AvailableSlot? earliest = null;
            foreach (var id in ids)
            {
                var first = SearchPractitioner(id, search, ct, true, withinSingleClinicDay)
                    .Items.FirstOrDefault();
                if (first is null || (earliest is not null && first.StartsAt >= earliest.StartsAt))
                {
                    continue;
                }

                earliest = first;
                // IDs are ordered, so no later practitioner can win a tie at the lower bound.
                if (first.StartsAt == search.From)
                {
                    break;
                }
            }

            if (earliest is not null)
            {
                result.Add(serviceId, earliest);
            }
        }

        return result;
    }

    // Batched reads are independent of team size.
    private async Task<IReadOnlyDictionary<Guid, SlotSearchResult>> SearchManyAsync(
        Guid clinic,
        IReadOnlyList<Guid> practitionerIds,
        Guid serviceId,
        DateTimeOffset from,
        DateTimeOffset to,
        int stepMinutes,
        CancellationToken ct,
        bool? blocksPractitioner
    )
    {
        EnsureValidSearch(from, to, stepMinutes);
        var ids = practitionerIds.Distinct().ToArray();
        if (ids.Length == 0)
        {
            return new Dictionary<Guid, SlotSearchResult>();
        }

        var searches = await LoadSearchesAsync(
            clinic,
            ids,
            [serviceId],
            from,
            to,
            stepMinutes,
            ct,
            blocksPractitioner
        );
        var search = searches[serviceId];
        return ids.ToDictionary(id => id, id => SearchPractitioner(id, search, ct));
    }

    private static void EnsureValidSearch(DateTimeOffset from, DateTimeOffset to, int stepMinutes)
    {
        if (
            to <= from
            || to - from > TimeSpan.FromDays(7)
            || stepMinutes is < 5 or > 60
            || stepMinutes % 5 != 0
        )
        {
            throw new DomainException("Pesquise até 7 dias, com passos de 5 a 60 minutos em múltiplos de 5.");
        }
    }

    private async Task<Dictionary<Guid, SlotSearchContext>> LoadSearchesAsync(
        Guid clinic,
        Guid[] ids,
        Guid[] serviceIds,
        DateTimeOffset from,
        DateTimeOffset to,
        int stepMinutes,
        CancellationToken ct,
        bool? blocksPractitioner
    )
    {
        if (scope.OwnAgendaOnly && ids.Any(id => id != scope.PractitionerId))
        {
            throw new NotFoundException();
        }

        var active = await db
            .Practitioners.AsNoTracking()
            .Where(x => x.ClinicId == clinic && ids.Contains(x.Id) && x.Active)
            .Select(x => x.Id)
            .ToListAsync(ct);
        if (active.Count != ids.Length)
        {
            throw new NotFoundException();
        }

        var clinicZone = await db.Clinics.Where(x => x.Id == clinic).Select(x => x.TimeZone).SingleAsync(ct);
        var services = await LoadServicesAsync(clinic, serviceIds, blocksPractitioner, ct);
        var schedules = await db
            .PractitionerAvailability.AsNoTracking()
            .Where(x => x.ClinicId == clinic && ids.Contains(x.PractitionerId))
            .ToDictionaryAsync(x => x.PractitionerId, ct);
        var (staff, staffIds, organizationIds, maxBuffer) = await LoadStaffAsync(clinic, ids, ct);
        var fromUtc = from.ToUniversalTime();
        var toUtc = to.ToUniversalTime();
        var busy = await LoadBusyAsync(
            clinic,
            ids,
            staffIds,
            organizationIds,
            services.Values,
            fromUtc,
            toUtc,
            maxBuffer,
            ct
        );
        return services.ToDictionary(
            pair => pair.Key,
            pair => new SlotSearchContext(
                clinic,
                clinicZone,
                stepMinutes,
                fromUtc,
                toUtc,
                pair.Value,
                schedules,
                staff,
                busy,
                MachineBusy(busy, clinic, pair.Value)
            )
        );
    }

    private async Task<Dictionary<Guid, ServiceRequirements>> LoadServicesAsync(
        Guid clinic,
        Guid[] serviceIds,
        bool? blocksPractitioner,
        CancellationToken ct
    )
    {
        var services = await db
            .Services.Where(x => x.ClinicId == clinic && serviceIds.Contains(x.Id) && x.Active)
            .Select(x => new
            {
                x.Id,
                x.DurationMinutes,
                x.EquipmentId,
                x.OccupiesPractitioner,
                CleanupMinutes = db
                    .Equipment.Where(e =>
                        e.ClinicId == x.ClinicId && e.Id == x.EquipmentId && e.Active && !e.InMaintenance
                    )
                    .Select(e => (int?)e.CleanupMinutes)
                    .SingleOrDefault(),
            })
            .ToDictionaryAsync(
                x => x.Id,
                x => new ServiceRequirements(
                    x.DurationMinutes,
                    x.EquipmentId,
                    x.CleanupMinutes,
                    blocksPractitioner ?? x.OccupiesPractitioner
                ),
                ct
            );
        if (services.Count != serviceIds.Length)
        {
            throw new NotFoundException();
        }

        return services;
    }

    private async Task<(
        IReadOnlyDictionary<Guid, StaffMember> Staff,
        Guid[] StaffIds,
        Guid[] OrganizationIds,
        int MaxBuffer
    )> LoadStaffAsync(Guid clinic, Guid[] ids, CancellationToken ct)
    {
        var links = await (
            from link in db.PractitionerStaffLinks.AsNoTracking()
            where link.ClinicId == clinic && ids.Contains(link.PractitionerId)
            join staff in db.StaffMembers.AsNoTracking()
                on new { link.OrganizationId, Id = link.StaffMemberId } equals new
                {
                    staff.OrganizationId,
                    staff.Id,
                }
            select new { link.PractitionerId, Staff = staff }
        ).ToDictionaryAsync(x => x.PractitionerId, x => x.Staff, ct);
        var staffIds = links.Values.Select(x => x.Id).Distinct().ToArray();
        var organizationIds = links.Values.Select(x => x.OrganizationId).Distinct().ToArray();
        var maxBuffer = links.Count == 0 ? 0 : links.Values.Max(x => x.TransferBufferMinutes);
        return (links, staffIds, organizationIds, maxBuffer);
    }

    private async Task<IReadOnlyList<BusyAppointment>> LoadBusyAsync(
        Guid clinic,
        Guid[] ids,
        Guid[] staffIds,
        Guid[] organizationIds,
        IReadOnlyCollection<ServiceRequirements> services,
        DateTimeOffset from,
        DateTimeOffset to,
        int maxBuffer,
        CancellationToken ct
    )
    {
        var paddedFrom = from.AddMinutes(-maxBuffer);
        var paddedTo = to.AddMinutes(maxBuffer);
        // Fetch the union once. SlotConflicts still checks the exact cleanup of each service.
        var machineTo = to.AddMinutes(services.Max(x => x.CleanupMinutes ?? 0));
        var equipmentIds = services
            .Where(x => x.EquipmentId.HasValue)
            .Select(x => x.EquipmentId!.Value)
            .ToArray();
        var overlapping = OverlappingSearch(
            db.Appointments.AsNoTracking()
                .Where(x =>
                    !x.PendingApproval
                    && x.StartsAt
                        > paddedFrom.AddMinutes(-Rules.MaxDurationMinutes - Equipment.MaxCleanupMinutes)
                    && BookedStatuses.Contains(x.Status)
                ),
            clinic,
            ids,
            staffIds,
            organizationIds,
            equipmentIds,
            services.Any(x => x.OccupiesPractitioner),
            from,
            machineTo,
            paddedFrom,
            paddedTo
        );
        return await overlapping
            .Select(x => new BusyAppointment(
                x.ClinicId,
                x.PractitionerId,
                x.EquipmentId,
                x.EquipmentBusyUntilUtc,
                x.BlocksPractitioner,
                x.StaffMemberId,
                x.StaffOrganizationId,
                x.StartsAt,
                x.EndsAt
            ))
            .ToListAsync(ct);
    }

    // Machine occupancy and practitioner occupancy are independent reasons a slot is taken.
    private static IQueryable<Appointment> OverlappingSearch(
        IQueryable<Appointment> query,
        Guid clinic,
        Guid[] ids,
        Guid[] staffIds,
        Guid[] organizationIds,
        Guid[] equipmentIds,
        bool occupiesPractitioner,
        DateTimeOffset from,
        DateTimeOffset machineTo,
        DateTimeOffset paddedFrom,
        DateTimeOffset paddedTo
    )
    {
        return query.Where(x =>
            (
                x.ClinicId == clinic
                && x.EquipmentId.HasValue
                && equipmentIds.Contains(x.EquipmentId.Value)
                && x.StartsAt < machineTo
                && x.EquipmentBusyUntilUtc > from
            )
            || (
                occupiesPractitioner
                && x.BlocksPractitioner
                && x.StartsAt < paddedTo
                && x.EndsAt > paddedFrom
                && (
                    x.ClinicId == clinic && ids.Contains(x.PractitionerId)
                    || x.StaffMemberId.HasValue
                        && staffIds.Contains(x.StaffMemberId.Value)
                        && x.StaffOrganizationId.HasValue
                        && organizationIds.Contains(x.StaffOrganizationId.Value)
                )
            )
        );
    }

    private static IReadOnlyList<BusyAppointment> MachineBusy(
        IReadOnlyList<BusyAppointment> busy,
        Guid clinic,
        ServiceRequirements service
    )
    {
        return service.EquipmentId.HasValue
            ? busy.Where(x => x.ClinicId == clinic && x.EquipmentId == service.EquipmentId).ToArray()
            : [];
    }

    private SlotSearchResult SearchPractitioner(
        Guid id,
        SlotSearchContext search,
        CancellationToken ct,
        bool firstOnly = false,
        bool withinSingleClinicDay = false
    )
    {
        search.Schedules.TryGetValue(id, out var schedule);
        search.Staff.TryGetValue(id, out var staff);
        var zone = schedule?.TimeZone ?? search.ClinicTimeZone;
        // A deactivated machine offers no slots; the practitioner may still be free for other services.
        if (staff is { Active: false } || MachineUnavailable(search.Service))
        {
            return new SlotSearchResult([], zone, false);
        }

        var buffer = staff?.TransferBufferMinutes ?? 0;
        var occupied = OccupiedByPractitioner(search, id, staff);
        var found = new List<AvailableSlot>();
        var truncated = false;
        TimeZoneInfo? clinicZone = null;
        var clinicDayEndUtc = DateTimeOffset.MaxValue;
        if (withinSingleClinicDay)
        {
            clinicZone = TimeZoneInfo.FindSystemTimeZoneById(search.ClinicTimeZone);
            clinicDayEndUtc = ClinicDayEndUtc(search.From, clinicZone);
        }
        for (
            var start = search.From;
            start.AddMinutes(search.Service.DurationMinutes) <= search.To;
            start = start.AddMinutes(search.StepMinutes)
        )
        {
            ct.ThrowIfCancellationRequested();
            var end = start.AddMinutes(search.Service.DurationMinutes);
            if (withinSingleClinicDay)
            {
                if (start >= clinicDayEndUtc)
                    clinicDayEndUtc = ClinicDayEndUtc(start, clinicZone!);
                // Online booking never crosses clinic local midnight; ending exactly at 00:00 is allowed.
                if (end > clinicDayEndUtc)
                    continue;
            }
            if (schedule is not null && !schedule.Allows(start, end))
            {
                continue;
            }

            if (SlotConflicts(search, start, end, buffer, occupied))
            {
                continue;
            }

            if (found.Count == 200)
            {
                truncated = true;
                break;
            }

            found.Add(new AvailableSlot(id, start, end));
            if (firstOnly)
            {
                break;
            }
        }

        return new SlotSearchResult(found, zone, truncated);
    }

    // UTC instant of the next clinic-local midnight after <paramref name="instant"/>; LocalDayStart
    // keeps 00:00 correct across DST gaps and repeated hours.
    private static DateTimeOffset ClinicDayEndUtc(DateTimeOffset instant, TimeZoneInfo zone)
    {
        return GabineteFlow.Domain.Rules.LocalDayStartUtc(
            DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime).AddDays(1),
            zone
        );
    }

    private static bool MachineUnavailable(ServiceRequirements service)
    {
        return service.EquipmentId.HasValue && service.CleanupMinutes is null;
    }

    private static IReadOnlyList<BusyAppointment> OccupiedByPractitioner(
        SlotSearchContext search,
        Guid practitionerId,
        StaffMember? staff
    )
    {
        return search.Service.OccupiesPractitioner
            ? search
                .Busy.Where(x =>
                    x.BlocksPractitioner
                    && (
                        x.ClinicId == search.Clinic && x.PractitionerId == practitionerId
                        || staff is not null
                            && x.StaffMemberId == staff.Id
                            && x.StaffOrganizationId == staff.OrganizationId
                    )
                )
                .ToArray()
            : [];
    }

    private static bool SlotConflicts(
        SlotSearchContext search,
        DateTimeOffset start,
        DateTimeOffset end,
        int buffer,
        IReadOnlyList<BusyAppointment> occupied
    )
    {
        var cleanup = search.Service.CleanupMinutes ?? 0;
        return search.MachineBusy.Any(x =>
                x.StartsAt < end.AddMinutes(cleanup) && x.EquipmentBusyUntilUtc > start
            )
            || occupied.Any(x =>
                x.StartsAt < end.AddMinutes(x.ClinicId == search.Clinic ? 0 : buffer)
                && x.EndsAt > start.AddMinutes(x.ClinicId == search.Clinic ? 0 : -buffer)
            );
    }

    private sealed record ServiceRequirements(
        int DurationMinutes,
        Guid? EquipmentId,
        int? CleanupMinutes,
        bool OccupiesPractitioner
    );

    private sealed record BusyAppointment(
        Guid ClinicId,
        Guid PractitionerId,
        Guid? EquipmentId,
        DateTimeOffset? EquipmentBusyUntilUtc,
        bool BlocksPractitioner,
        Guid? StaffMemberId,
        Guid? StaffOrganizationId,
        DateTimeOffset StartsAt,
        DateTimeOffset EndsAt
    );

    private sealed record SlotSearchContext(
        Guid Clinic,
        string ClinicTimeZone,
        int StepMinutes,
        DateTimeOffset From,
        DateTimeOffset To,
        ServiceRequirements Service,
        IReadOnlyDictionary<Guid, PractitionerAvailability> Schedules,
        IReadOnlyDictionary<Guid, StaffMember> Staff,
        IReadOnlyList<BusyAppointment> Busy,
        IReadOnlyList<BusyAppointment> MachineBusy
    );
}
