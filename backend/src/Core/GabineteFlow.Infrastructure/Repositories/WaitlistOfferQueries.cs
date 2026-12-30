using GabineteFlow.Application.Abstractions;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Persistence.Postgres;
using GabineteFlow.Scheduling.SmartScheduling;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

internal static class WaitlistOfferQueries
{
    internal static IQueryable<WaitlistOfferDetails> Details(
        ApplicationDbContext db,
        Guid clinic,
        IQueryable<WaitlistOffer> offers
    ) =>
        from offer in offers.AsNoTracking()
        join establishment in db.Clinics on offer.ClinicId equals establishment.Id
        join service in db.Services
            on new { offer.ClinicId, Id = offer.ServiceId } equals new { service.ClinicId, service.Id }
        join practitioner in db.Practitioners
            on new { offer.ClinicId, Id = offer.PractitionerId } equals new
            {
                practitioner.ClinicId,
                practitioner.Id,
            }
        where offer.ClinicId == clinic
        orderby offer.CreatedAtUtc descending, offer.Id
        select new WaitlistOfferDetails(
            offer,
            establishment.Name,
            establishment.TimeZone,
            service.Name,
            practitioner.Name
        );

    internal static async Task<int> CleanupMinutesAsync(
        ApplicationDbContext db,
        Guid clinic,
        Guid? equipmentId,
        CancellationToken ct
    ) =>
        equipmentId is null
            ? 0
            : await db
                .Equipment.Where(e => e.ClinicId == clinic && e.Id == equipmentId)
                .Select(e => (int?)e.CleanupMinutes)
                .SingleOrDefaultAsync(ct)
                ?? 0;

    internal static async Task ExpirePendingAsync(
        ApplicationDbContext db,
        Guid clinic,
        Guid entryId,
        Guid? exceptOfferId,
        Appointment? booked,
        Guid? vacancyId,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var pending = db.WaitlistOffers.Where(o =>
            o.ClinicId == clinic && o.Id != exceptOfferId && o.Status == "Pending"
        );
        if (booked is null)
            pending = pending.Where(o => o.WaitlistEntryId == entryId);
        else
        {
            var cleanup = await CleanupMinutesAsync(db, clinic, booked.EquipmentId, ct);
            var startsAt = booked.StartsAt;
            var endsAt = booked.EndsAt;
            var practitionerId = booked.PractitionerId;
            var blocksPractitioner = booked.BlocksPractitioner;
            var equipmentId = booked.EquipmentId;
            var equipmentBusyUntil = booked.EquipmentBusyUntilUtc;
            pending = pending.Where(o =>
                o.WaitlistEntryId == entryId
                || (vacancyId != null && o.VacancyId == vacancyId)
                || (
                    blocksPractitioner
                    && o.PractitionerId == practitionerId
                    && o.StartsAt < endsAt
                    && o.EndsAt > startsAt
                    && db.Services.Any(s =>
                        s.ClinicId == clinic && s.Id == o.ServiceId && s.OccupiesPractitioner
                    )
                )
                || (
                    equipmentId != null
                    && o.EquipmentId == equipmentId
                    && o.StartsAt < equipmentBusyUntil
                    && o.EndsAt.AddMinutes(cleanup) > startsAt
                )
            );
        }

        foreach (var offer in await pending.OrderBy(o => o.Id).ForUpdate().ToListAsync(ct))
            offer.Expire(now);
    }

    // Serialize creation and public decisions before taking individual row locks. Otherwise two
    // winners can each hold their own offer while waiting for the other's row or the schedule lock.
    internal static async Task LockOffersAsync(ApplicationDbContext db, Guid clinic, CancellationToken ct)
    {
        await db.Database.LockTimeoutAsync(TimeSpan.FromSeconds(3), ct);
        try
        {
            await db.Database.AdvisoryLockAsync($"waitlist-offers:{clinic}", ct);
        }
        catch (PostgresException ex) when (ex.SqlState == "55P03")
        {
            throw new ConflictException("A vaga está a ser tratada. Tente novamente.");
        }
    }

    internal static async Task<WaitlistOffer> LockOfferAsync(
        ApplicationDbContext db,
        Guid clinic,
        Guid offerId,
        CancellationToken ct
    ) =>
        await db
            .WaitlistOffers.ForUpdate()
            .SingleOrDefaultAsync(o => o.ClinicId == clinic && o.Id == offerId, ct)
        ?? throw new NotFoundException();

    internal static async Task<WaitlistEntry> LockEntryAsync(
        ApplicationDbContext db,
        Guid clinic,
        Guid id,
        CancellationToken ct
    )
    {
        await db.Database.LockTimeoutAsync(TimeSpan.FromSeconds(3), ct);
        try
        {
            await db.Database.AdvisoryLockAsync($"waitlist:{clinic}:{id}", ct);
            return await db
                    .WaitlistEntries.ForUpdate()
                    .SingleOrDefaultAsync(e => e.ClinicId == clinic && e.Id == id, ct)
                ?? throw new NotFoundException();
        }
        catch (PostgresException ex) when (ex.SqlState == "55P03")
        {
            throw new ConflictException(
                "A entrada está a ser tratada por outra pessoa. Atualize e tente novamente."
            );
        }
    }
}
