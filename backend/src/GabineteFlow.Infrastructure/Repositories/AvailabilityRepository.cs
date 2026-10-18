using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Availability;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class AvailabilityRepository(ApplicationDbContext db, TimeProvider clock)
    : IAvailabilityRepository
{
    // Shared by bookings, reschedules, transitions and availability changes on all API instances.
    public static Task LockAsync(
        ApplicationDbContext db,
        Guid clinic,
        Guid practitioner,
        CancellationToken ct
    ) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({$"schedule:{clinic}:{practitioner}"}, 0))",
            ct
        );

    // Always acquire practitioner before patient; a fixed order avoids lock cycles.
    internal static Task LockPatientAsync(
        ApplicationDbContext db,
        Guid clinic,
        Guid patient,
        CancellationToken ct
    ) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({$"schedule-patient:{patient}"}, 0))",
            ct
        );

    public async Task<AvailabilityView> GetAsync(Guid clinic, Guid practitioner, CancellationToken ct)
    {
        var zone =
            await db
                .Practitioners.Where(x => x.ClinicId == clinic && x.Id == practitioner)
                .Join(db.Clinics, x => x.ClinicId, x => x.Id, (_, c) => c.TimeZone)
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        var schedule = await db
            .PractitionerAvailability.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == clinic && x.PractitionerId == practitioner, ct);
        return schedule?.ToView() ?? new(practitioner, zone, false, [], [], 0);
    }

    public async Task<AvailabilityView> UpdateAsync(
        ClinicContext context,
        Guid practitioner,
        AvailabilityDefinition definition,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, context.ClinicId, practitioner, ct);
        var zone =
            await db
                .Practitioners.Where(x => x.ClinicId == context.ClinicId && x.Id == practitioner && x.Active)
                .Join(db.Clinics, x => x.ClinicId, x => x.Id, (_, c) => c.TimeZone)
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        var schedule = await db.PractitionerAvailability.SingleOrDefaultAsync(
            x => x.ClinicId == context.ClinicId && x.PractitionerId == practitioner,
            ct
        );
        if (schedule is null)
        {
            schedule = new(context.ClinicId, practitioner, zone, definition);
            db.PractitionerAvailability.Add(schedule);
        }
        else
            schedule.Apply(zone, definition);

        var now = clock.GetUtcNow();
        var bookings = db
            .Appointments.AsNoTracking()
            .Where(x =>
                x.ClinicId == context.ClinicId
                && x.PractitionerId == practitioner
                && x.EndsAt > now
                && (x.Status == AppointmentStatus.Scheduled || x.Status == AppointmentStatus.Confirmed)
            );
        await foreach (var booking in bookings.AsAsyncEnumerable()
                           .WithCancellation(ct))
            if (!schedule.Allows(booking.StartsAt, booking.EndsAt))
                throw new ConflictException(
                    "Existem marcações fora do novo horário. Reagende ou cancele essas marcações antes de alterar a disponibilidade."
                );

        db.AuditEntries.Add(
            new(context.ClinicId, context.ActorId, "Availability.Updated", practitioner, now)
        );
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return schedule.ToView();
    }

    internal static async Task EnsureAvailableAsync(
        ApplicationDbContext db,
        Guid clinic,
        Guid practitioner,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken ct
    )
    {
        var schedule = await db
            .PractitionerAvailability.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == clinic && x.PractitionerId == practitioner, ct);
        if (schedule is not null && !schedule.Allows(start, end))
            throw new ConflictException(
                "A marcação está fora do horário do profissional ou coincide com uma ausência."
            );
    }
}
