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
    ) =>
        (await SearchManyAsync(clinic, [practitionerId], serviceId, from, to, stepMinutes, ct))[
            practitionerId
        ];

    public async Task<SlotSearchResult> SearchForAppointmentAsync(
        Guid clinic,
        Appointment appointment,
        DateTimeOffset from,
        DateTimeOffset to,
        int stepMinutes,
        CancellationToken ct
    ) =>
        (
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

    public Task<IReadOnlyDictionary<Guid, SlotSearchResult>> SearchManyAsync(
        Guid clinic,
        IReadOnlyList<Guid> practitionerIds,
        Guid serviceId,
        DateTimeOffset from,
        DateTimeOffset to,
        int stepMinutes,
        CancellationToken ct
    ) => SearchManyAsync(clinic, practitionerIds, serviceId, from, to, stepMinutes, ct, null);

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
            return new Dictionary<Guid, SlotSearchResult>();
        if (scope.OwnAgendaOnly && ids.Any(id => id != scope.PractitionerId))
            throw new NotFoundException();
        var search = await LoadSearchAsync(
            clinic,
            ids,
            serviceId,
            from,
            to,
            stepMinutes,
            ct,
            blocksPractitioner
        );
        var result = new Dictionary<Guid, SlotSearchResult>();
        foreach (var id in ids)
            result[id] = SearchPractitioner(id, search, ct);
        return result;
    }

    private static void EnsureValidSearch(DateTimeOffset from, DateTimeOffset to, int stepMinutes)
    {
        if (
            to <= from
            || to - from > TimeSpan.FromDays(7)
            || stepMinutes is < 5 or > 60
            || stepMinutes % 5 != 0
        )
            throw new DomainException("Pesquise até 7 dias, com passos de 5 a 60 minutos em múltiplos de 5.");
    }

    private async Task<SlotSearchContext> LoadSearchAsync(
        Guid clinic,
        Guid[] ids,
        Guid serviceId,
        DateTimeOffset from,
        DateTimeOffset to,
        int stepMinutes,
        CancellationToken ct,
        bool? blocksPractitioner
    )
    {
        var active = await db
            .Practitioners.AsNoTracking()
            .Where(x => x.ClinicId == clinic && ids.Contains(x.Id) && x.Active)
            .Select(x => x.Id)
            .ToListAsync(ct);
        if (active.Count != ids.Length)
            throw new NotFoundException();
        var clinicZone = await db.Clinics.Where(x => x.Id == clinic).Select(x => x.TimeZone).SingleAsync(ct);
        var service = await LoadServiceAsync(clinic, serviceId, blocksPractitioner, ct);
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
            service,
            fromUtc,
            toUtc,
            maxBuffer,
            ct
        );
        return new(
            clinic,
            clinicZone,
            stepMinutes,
            fromUtc,
            toUtc,
            service,
            schedules,
            staff,
            busy,
            MachineBusy(busy, clinic, service)
        );
    }

    private async Task<ServiceRequirements> LoadServiceAsync(
        Guid clinic,
        Guid serviceId,
        bool? blocksPractitioner,
        CancellationToken ct
    )
    {
        var service =
            await db
                .Services.Where(x => x.ClinicId == clinic && x.Id == serviceId && x.Active)
                .Select(x => new
                {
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
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        return new(
            service.DurationMinutes,
            service.EquipmentId,
            service.CleanupMinutes,
            blocksPractitioner ?? service.OccupiesPractitioner
        );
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
        ServiceRequirements service,
        DateTimeOffset from,
        DateTimeOffset to,
        int maxBuffer,
        CancellationToken ct
    )
    {
        var paddedFrom = from.AddMinutes(-maxBuffer);
        var paddedTo = to.AddMinutes(maxBuffer);
        var machineTo = to.AddMinutes(service.CleanupMinutes ?? 0);
        var overlapping = OverlappingSearch(
            db.Appointments.AsNoTracking()
                .Where(x =>
                    !x.PendingApproval
                    && x.StartsAt
                        > paddedFrom.AddMinutes(
                            -GabineteFlow.Domain.Rules.MaxDurationMinutes - Equipment.MaxCleanupMinutes
                        )
                    && BookedStatuses.Contains(x.Status)
                ),
            clinic,
            ids,
            staffIds,
            organizationIds,
            service,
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
        ServiceRequirements service,
        DateTimeOffset from,
        DateTimeOffset machineTo,
        DateTimeOffset paddedFrom,
        DateTimeOffset paddedTo
    ) =>
        query.Where(x =>
            (
                service.EquipmentId.HasValue
                && x.ClinicId == clinic
                && x.EquipmentId == service.EquipmentId
                && x.StartsAt < machineTo
                && x.EquipmentBusyUntilUtc > from
            )
            || (
                service.OccupiesPractitioner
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

    private static IReadOnlyList<BusyAppointment> MachineBusy(
        IReadOnlyList<BusyAppointment> busy,
        Guid clinic,
        ServiceRequirements service
    ) =>
        service.EquipmentId.HasValue
            ? busy.Where(x => x.ClinicId == clinic && x.EquipmentId == service.EquipmentId).ToArray()
            : [];

    private SlotSearchResult SearchPractitioner(Guid id, SlotSearchContext search, CancellationToken ct)
    {
        search.Schedules.TryGetValue(id, out var schedule);
        search.Staff.TryGetValue(id, out var staff);
        var zone = schedule?.TimeZone ?? search.ClinicTimeZone;
        // A deactivated machine offers no slots; the practitioner may still be free for other services.
        if (staff is { Active: false } || MachineUnavailable(search.Service))
            return new([], zone, false);
        var buffer = staff?.TransferBufferMinutes ?? 0;
        var occupied = OccupiedByPractitioner(search, id, staff, buffer);
        var found = new List<AvailableSlot>();
        var truncated = false;
        for (
            var start = search.From;
            start.AddMinutes(search.Service.DurationMinutes) <= search.To;
            start = start.AddMinutes(search.StepMinutes)
        )
        {
            ct.ThrowIfCancellationRequested();
            var end = start.AddMinutes(search.Service.DurationMinutes);
            if (schedule is not null && !schedule.Allows(start, end))
                continue;
            if (SlotConflicts(search, start, end, buffer, occupied))
                continue;
            if (found.Count == 200)
            {
                truncated = true;
                break;
            }
            found.Add(new(id, start, end));
        }
        return new(found, zone, truncated);
    }

    private static bool MachineUnavailable(ServiceRequirements service) =>
        service.EquipmentId.HasValue && service.CleanupMinutes is null;

    private static IReadOnlyList<BusyAppointment> OccupiedByPractitioner(
        SlotSearchContext search,
        Guid practitionerId,
        StaffMember? staff,
        int buffer
    ) =>
        search.Service.OccupiesPractitioner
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
