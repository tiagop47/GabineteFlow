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
    )
    {
        if (
            to <= from
            || to - from > TimeSpan.FromDays(7)
            || stepMinutes is < 5 or > 60
            || stepMinutes % 5 != 0
        )
            throw new DomainException("Pesquise até 7 dias, com passos de 5 a 60 minutos em múltiplos de 5.");
        if (scope.OwnAgendaOnly && scope.PractitionerId != practitionerId)
            throw new NotFoundException();
        if (
            !await db.Practitioners.AnyAsync(
                x => x.ClinicId == clinic && x.Id == practitionerId && x.Active,
                ct
            )
        )
            throw new NotFoundException();
        var duration =
            await db
                .Services.Where(x => x.ClinicId == clinic && x.Id == serviceId && x.Active)
                .Select(x => (int?)x.DurationMinutes)
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        var schedule = await db
            .PractitionerAvailability.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == clinic && x.PractitionerId == practitionerId, ct);
        var zone =
            schedule?.TimeZone
            ?? await db.Clinics.Where(x => x.Id == clinic).Select(x => x.TimeZone).SingleAsync(ct);
        var staff = await (
            from link in db.PractitionerStaffLinks.AsNoTracking()
            where link.ClinicId == clinic && link.PractitionerId == practitionerId
            join s in db.StaffMembers.AsNoTracking()
                on new { link.OrganizationId, Id = link.StaffMemberId } equals new { s.OrganizationId, s.Id }
            select s
        ).SingleOrDefaultAsync(ct);
        if (staff is { Active: false })
            return new([], zone, false);
        var buffer = staff?.TransferBufferMinutes ?? 0;
        var paddedFrom = from.AddMinutes(-buffer);
        var paddedTo = to.AddMinutes(buffer);
        var staffId = staff?.Id;
        var organizationId = staff?.OrganizationId;
        var busy = await db
            .Appointments.AsNoTracking()
            .Where(x =>
                (
                    x.ClinicId == clinic && x.PractitionerId == practitionerId
                    || staffId.HasValue
                        && x.StaffMemberId == staffId
                        && x.StaffOrganizationId == organizationId
                )
                && x.StartsAt < paddedTo
                && x.StartsAt > paddedFrom.AddMinutes(-GabineteFlow.Domain.Rules.MaxDurationMinutes)
                && x.EndsAt > paddedFrom
                && (
                    x.Status == AppointmentStatus.Scheduled
                    || x.Status == AppointmentStatus.Confirmed
                    || x.Status == AppointmentStatus.Completed
                )
            )
            .Select(x => new
            {
                x.ClinicId,
                x.StartsAt,
                x.EndsAt,
            })
            .ToListAsync(ct);
        var result = new List<AvailableSlot>();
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
                busy.Any(x =>
                    x.StartsAt < end.AddMinutes(x.ClinicId == clinic ? 0 : buffer)
                    && x.EndsAt > start.AddMinutes(x.ClinicId == clinic ? 0 : -buffer)
                )
            )
                continue;
            if (result.Count == 200)
                return new(result, zone, true);
            result.Add(new(practitionerId, start, end));
        }
        return new(result, zone, false);
    }
}
