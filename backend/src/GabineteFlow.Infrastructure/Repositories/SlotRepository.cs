using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class SlotRepository(ApplicationDbContext db, AgendaAccessContext scope) : ISlotRepository
{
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
        if (
            to <= from
            || to - from > TimeSpan.FromDays(7)
            || stepMinutes is < 5 or > 60
            || stepMinutes % 5 != 0
        )
            throw new DomainException("Pesquise até 7 dias, com passos de 5 a 60 minutos em múltiplos de 5.");
        var ids = practitionerIds.Distinct().ToArray();
        if (ids.Length == 0)
            return new Dictionary<Guid, SlotSearchResult>();
        if (scope.OwnAgendaOnly && ids.Any(id => id != scope.PractitionerId))
            throw new NotFoundException();
        var active = await db
            .Practitioners.AsNoTracking()
            .Where(x => x.ClinicId == clinic && ids.Contains(x.Id) && x.Active)
            .Select(x => x.Id)
            .ToListAsync(ct);
        if (active.Count != ids.Length)
            throw new NotFoundException();
        var clinicZone = await db.Clinics.Where(x => x.Id == clinic).Select(x => x.TimeZone).SingleAsync(ct);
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
        var duration = service.DurationMinutes;
        var equipment = service.EquipmentId;
        var cleanup = service.CleanupMinutes.GetValueOrDefault();
        var occupiesPractitioner = blocksPractitioner ?? service.OccupiesPractitioner;
        from = from.ToUniversalTime();
        to = to.ToUniversalTime();
        var schedules = await db
            .PractitionerAvailability.AsNoTracking()
            .Where(x => x.ClinicId == clinic && ids.Contains(x.PractitionerId))
            .ToDictionaryAsync(x => x.PractitionerId, ct);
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
        var orgIds = links.Values.Select(x => x.OrganizationId).Distinct().ToArray();
        var maxBuffer = links.Count == 0 ? 0 : links.Values.Max(x => x.TransferBufferMinutes);
        var paddedFrom = from.AddMinutes(-maxBuffer);
        var paddedTo = to.AddMinutes(maxBuffer);
        var machineTo = to.AddMinutes(cleanup);
        var busy = await db
            .Appointments.AsNoTracking()
            .Where(x =>
                !x.PendingApproval
                && (
                    equipment.HasValue
                        && x.ClinicId == clinic
                        && x.EquipmentId == equipment
                        && x.StartsAt < machineTo
                        && x.EquipmentBusyUntilUtc > from
                    || occupiesPractitioner
                        && x.BlocksPractitioner
                        && x.StartsAt < paddedTo
                        && x.EndsAt > paddedFrom
                        && (
                            x.ClinicId == clinic && ids.Contains(x.PractitionerId)
                            || x.StaffMemberId.HasValue
                                && staffIds.Contains(x.StaffMemberId.Value)
                                && x.StaffOrganizationId.HasValue
                                && orgIds.Contains(x.StaffOrganizationId.Value)
                        )
                )
                && x.StartsAt
                    > paddedFrom.AddMinutes(
                        -GabineteFlow.Domain.Rules.MaxDurationMinutes - Equipment.MaxCleanupMinutes
                    )
                && (
                    x.Status == AppointmentStatus.Scheduled
                    || x.Status == AppointmentStatus.Confirmed
                    || x.Status == AppointmentStatus.Completed
                )
            )
            .Select(x => new
            {
                x.ClinicId,
                x.PractitionerId,
                x.EquipmentId,
                x.EquipmentBusyUntilUtc,
                x.BlocksPractitioner,
                x.StaffMemberId,
                x.StaffOrganizationId,
                x.StartsAt,
                x.EndsAt,
            })
            .ToListAsync(ct);
        var machineBusy = busy.Where(x =>
                equipment.HasValue && x.ClinicId == clinic && x.EquipmentId == equipment
            )
            .ToArray();
        var result = new Dictionary<Guid, SlotSearchResult>();
        foreach (var id in ids)
        {
            schedules.TryGetValue(id, out var schedule);
            links.TryGetValue(id, out var staff);
            var zone = schedule?.TimeZone ?? clinicZone;
            // A deactivated machine offers no slots; the practitioner may still be free for other services.
            if (staff is { Active: false } || equipment.HasValue && service.CleanupMinutes is null)
            {
                result[id] = new([], zone, false);
                continue;
            }
            var buffer = staff?.TransferBufferMinutes ?? 0;
            var occupied = busy.Where(x =>
                    occupiesPractitioner
                    && x.BlocksPractitioner
                    && (
                        x.ClinicId == clinic && x.PractitionerId == id
                        || staff is not null
                            && x.StaffMemberId == staff.Id
                            && x.StaffOrganizationId == staff.OrganizationId
                    )
                )
                .ToArray();
            var found = new List<AvailableSlot>();
            var truncated = false;
            for (
                var start = from.ToUniversalTime();
                start.AddMinutes(duration) <= to;
                start = start.AddMinutes(stepMinutes)
            )
            {
                ct.ThrowIfCancellationRequested();
                var end = start.AddMinutes(duration);
                if (schedule is not null && !schedule.Allows(start, end))
                    continue;
                if (
                    machineBusy.Any(x =>
                        x.StartsAt < end.AddMinutes(cleanup) && x.EquipmentBusyUntilUtc > start
                    )
                    || occupied.Any(x =>
                        x.StartsAt < end.AddMinutes(x.ClinicId == clinic ? 0 : buffer)
                        && x.EndsAt > start.AddMinutes(x.ClinicId == clinic ? 0 : -buffer)
                    )
                )
                    continue;
                if (found.Count == 200)
                {
                    truncated = true;
                    break;
                }
                found.Add(new(id, start, end));
            }
            result[id] = new(found, zone, truncated);
        }
        return result;
    }
}
