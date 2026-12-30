using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Domain.Security;
using GabineteFlow.Infrastructure.Integrations;
using GabineteFlow.Persistence.Postgres;
using GabineteFlow.Scheduling.SmartScheduling;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class PublicWaitlistOfferRepository(ApplicationDbContext db, TimeProvider clock)
    : IPublicWaitlistOfferRepository
{
    private const string Unavailable = "Esta vaga já foi preenchida ou deixou de estar disponível.";

    public async Task<PublicWaitlistOfferTarget> GetAsync(
        WaitlistOfferTokenPayload payload,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AdminEstablishmentStatusReader.RequireActiveAsync(db, payload.ClinicId, ct);
        var target = await TargetAsync(payload, ct);
        await transaction.CommitAsync(ct);
        return target;
    }

    public Task<WaitlistOfferDecision> ClaimAsync(
        WaitlistOfferTokenPayload payload,
        WaitlistOfferRequestKey? request,
        Func<WaitlistOffer, WaitlistEntry, CancellationToken, Task<CreatedAppointment>> schedule,
        CancellationToken ct
    ) => ApplyAsync(payload, request, schedule, false, ct);

    public Task<WaitlistOfferDecision> DeclineAsync(
        WaitlistOfferTokenPayload payload,
        bool removeFromWaitlist,
        WaitlistOfferRequestKey? request,
        CancellationToken ct
    ) => ApplyAsync(payload, request, null, removeFromWaitlist, ct);

    private async Task<WaitlistOfferDecision> ApplyAsync(
        WaitlistOfferTokenPayload payload,
        WaitlistOfferRequestKey? request,
        Func<WaitlistOffer, WaitlistEntry, CancellationToken, Task<CreatedAppointment>>? schedule,
        bool removeFromWaitlist,
        CancellationToken ct
    )
    {
        var clinic = payload.ClinicId;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (schedule is not null)
            await AvailabilityRepository.LockClinicAsync(db, clinic, ct);
        await AdminEstablishmentStatusReader.RequireActiveAsync(db, clinic, ct);
        try
        {
            await WaitlistOfferQueries.LockOffersAsync(db, clinic, ct);
            var offer = await WaitlistOfferQueries.LockOfferAsync(db, clinic, payload.OfferId, ct);
            EnsureCurrent(payload, offer);
            var previous = request is null
                ? null
                : await db
                    .IdempotencyRecords.AsNoTracking()
                    .SingleOrDefaultAsync(
                        x => x.ClinicId == clinic && x.ActorId == request.ActorId && x.Key == request.Key,
                        ct
                    );
            if (previous is not null && previous.RequestHash != request!.RequestHash)
                throw new ConflictException("Idempotency-Key já usada com dados diferentes.");

            var alreadyApplied =
                previous is not null || offer.Status == (schedule is null ? "Declined" : "Claimed");
            if (previous is null && schedule is null && offer.Status == "Declined" && removeFromWaitlist)
            {
                var now = clock.GetUtcNow();
                if (offer.HasElapsed(now))
                    throw new GoneException("Esta oferta de vaga expirou.");
                alreadyApplied = !await RemoveEntryAsync(offer, now, ct);
            }
            else if (!alreadyApplied)
            {
                var now = clock.GetUtcNow();
                if (offer.HasElapsed(now))
                    throw new GoneException("Esta oferta de vaga expirou.");
                if (offer.Status == "Expired")
                {
                    // A losing claimant sees a conflict while the advertised deadline is still open.
                    if (schedule is not null && await HasClaimedCompetitorAsync(offer, ct))
                        throw new ConflictException(Unavailable);
                    throw new GoneException("Esta oferta de vaga expirou.");
                }
                if (offer.Status != "Pending")
                    throw new ConflictException("Esta oferta já não está disponível.");

                if (schedule is not null)
                    await BookAsync(offer, schedule, ct);
                else
                    await DeclineAsync(offer, removeFromWaitlist, ct);
            }

            if (previous is null && request is not null)
            {
                // IdempotencyRecords has a clinic-scoped appointment FK. A decline references the
                // cancelled appointment which supplied the vacancy. A claim references its booking.
                var appointmentId =
                    offer.AppointmentId
                    ?? offer.VacancyId
                    ?? throw new ConflictException("A vaga de origem já não está disponível.");
                db.IdempotencyRecords.Add(
                    new IdempotencyRecord(
                        clinic,
                        request.ActorId,
                        request.Key,
                        request.RequestHash,
                        appointmentId
                    )
                );
            }

            if (!alreadyApplied || (previous is null && request is not null))
                await db.SaveChangesAsync(ct);
            var target = await TargetAsync(payload, ct);
            await transaction.CommitAsync(ct);
            return new(target, alreadyApplied, previous is not null);
        }
        catch (Exception ex)
            when (ex
                    is PostgresException { SqlState: "55P03" }
                        or DbUpdateException { InnerException: PostgresException { SqlState: "55P03" } }
            )
        {
            throw new ConflictException(Unavailable);
        }
    }

    private async Task BookAsync(
        WaitlistOffer offer,
        Func<WaitlistOffer, WaitlistEntry, CancellationToken, Task<CreatedAppointment>> schedule,
        CancellationToken ct
    )
    {
        var clinic = offer.ClinicId;
        var entry = await WaitlistOfferQueries.LockEntryAsync(db, clinic, offer.WaitlistEntryId, ct);
        if (entry.Status != "Waiting" || !await AvailableAsync(offer, entry, ct))
            throw new ConflictException(Unavailable);

        Appointment appointment;
        try
        {
            // ScheduleAsync joins this transaction, locks the current catalogue and flushes the
            // booking against the database exclusion constraints. Confirm on the tracked entity.
            var result = await schedule(offer, entry, ct);
            var booked = result.Appointment;
            (appointment, _) = await AppointmentScheduleLocks.AcquireAsync(
                db,
                clinic,
                db.Appointments.Where(a => a.ClinicId == clinic && a.Id == booked.Id),
                AppointmentScheduleOperation.Update,
                ct,
                booked.Version
            );
            if (
                result.Replayed
                || appointment.PatientId != entry.PatientId
                || appointment.ServiceId != offer.ServiceId
                || appointment.PractitionerId != offer.PractitionerId
                || appointment.EquipmentId != offer.EquipmentId
                || appointment.StartsAt != offer.StartsAt
                || appointment.EndsAt != offer.EndsAt
            )
                throw new ConflictException(Unavailable);
        }
        catch (Exception ex)
            when (ex is NotFoundException or DomainException || ex is ConflictException { Code: null })
        {
            throw new ConflictException(Unavailable);
        }

        var now = clock.GetUtcNow();
        offer.Claim(appointment.Id, now);
        appointment.ConfirmByClient(now);
        entry.Book(appointment.Id);
        await WaitlistOfferQueries.ExpirePendingAsync(
            db,
            clinic,
            entry.Id,
            offer.Id,
            appointment,
            offer.VacancyId,
            now,
            ct
        );
        Audit(clinic, "WaitlistOffer.Claimed", offer.Id, now);
        Audit(clinic, "Waitlist.Booked", entry.Id, now);
    }

    private async Task<bool> HasClaimedCompetitorAsync(WaitlistOffer offer, CancellationToken ct)
    {
        var clinic = offer.ClinicId;
        var cleanup = await WaitlistOfferQueries.CleanupMinutesAsync(db, clinic, offer.EquipmentId, ct);
        var equipmentEnd = offer.EndsAt.AddMinutes(cleanup);
        var occupiesPractitioner = await db.Services.AnyAsync(
            s => s.ClinicId == clinic && s.Id == offer.ServiceId && s.OccupiesPractitioner,
            ct
        );
        var bookings = SmartSchedulingRepository.CapacityBookings(db);
        return await db.WaitlistOffers.AnyAsync(
            o =>
                o.ClinicId == clinic
                && o.Id != offer.Id
                && o.Status == "Claimed"
                && (
                    (o.VacancyId != null && o.VacancyId == offer.VacancyId)
                    || bookings.Any(a =>
                        a.ClinicId == clinic
                        && a.Id == o.AppointmentId
                        && (
                            (
                                occupiesPractitioner
                                && a.BlocksPractitioner
                                && a.PractitionerId == offer.PractitionerId
                                && a.StartsAt < offer.EndsAt
                                && a.EndsAt > offer.StartsAt
                            )
                            || (
                                offer.EquipmentId != null
                                && a.EquipmentId == offer.EquipmentId
                                && a.StartsAt < equipmentEnd
                                && a.EquipmentBusyUntilUtc > offer.StartsAt
                            )
                        )
                    )
                ),
            ct
        );
    }

    private async Task DeclineAsync(WaitlistOffer offer, bool removeFromWaitlist, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        offer.Decline(now);
        if (removeFromWaitlist)
            await RemoveEntryAsync(offer, now, ct);
        Audit(offer.ClinicId, "WaitlistOffer.Declined", offer.Id, now);
    }

    private async Task<bool> RemoveEntryAsync(WaitlistOffer offer, DateTimeOffset now, CancellationToken ct)
    {
        var clinic = offer.ClinicId;
        var entry = await WaitlistOfferQueries.LockEntryAsync(db, clinic, offer.WaitlistEntryId, ct);
        if (entry.Status != "Waiting")
            return false;

        entry.Cancel();
        await WaitlistOfferQueries.ExpirePendingAsync(db, clinic, entry.Id, offer.Id, null, null, now, ct);
        Audit(clinic, "Waitlist.Cancelled", entry.Id, now);
        return true;
    }

    private void Audit(Guid clinic, string action, Guid resource, DateTimeOffset now) =>
        db.AuditEntries.Add(new AuditEntry(clinic, "public-client", action, resource, now));

    private static void EnsureCurrent(WaitlistOfferTokenPayload payload, WaitlistOffer offer)
    {
        if (
            offer.StartsAt.ToUnixTimeSeconds() != payload.StartsAtUnixSeconds
            || offer.ExpiresAtUtc.ToUnixTimeSeconds() != payload.ExpiresAt.ToUnixTimeSeconds()
        )
            throw new GoneException("Esta oferta de vaga expirou.");
    }

    private async Task<PublicWaitlistOfferTarget> TargetAsync(
        WaitlistOfferTokenPayload payload,
        CancellationToken ct
    )
    {
        var clinic = payload.ClinicId;
        var details =
            await WaitlistOfferQueries
                .Details(db, clinic, db.WaitlistOffers.Where(x => x.Id == payload.OfferId))
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        var offer = details.Offer;
        EnsureCurrent(payload, offer);
        var entry =
            await db
                .WaitlistEntries.AsNoTracking()
                .SingleOrDefaultAsync(e => e.ClinicId == clinic && e.Id == offer.WaitlistEntryId, ct)
            ?? throw new NotFoundException();
        var appointment = offer.AppointmentId is Guid appointmentId
            ? await db
                .Appointments.AsNoTracking()
                .Where(a => a.ClinicId == clinic && a.Id == appointmentId)
                .Select(a => new WaitlistOfferAppointmentSnapshot(
                    a.Status,
                    a.StartsAt,
                    a.EndsAt,
                    a.PractitionerId
                ))
                .SingleOrDefaultAsync(ct)
            : null;
        return new(details, entry.Status, await AvailableAsync(offer, entry, ct), appointment);
    }

    private async Task<bool> AvailableAsync(WaitlistOffer offer, WaitlistEntry entry, CancellationToken ct)
    {
        var clinic = offer.ClinicId;
        if (
            offer.StartsAt <= clock.GetUtcNow()
            || entry.OrganizationId != offer.OrganizationId
            || entry.ServiceId != offer.ServiceId
            || !await db.Patients.AnyAsync(
                p => p.OrganizationId == offer.OrganizationId && p.Id == entry.PatientId && p.Active,
                ct
            )
            || !await db.Practitioners.AnyAsync(
                p => p.ClinicId == clinic && p.Id == offer.PractitionerId && p.Active,
                ct
            )
        )
            return false;

        var service = await db
            .Services.AsNoTracking()
            .SingleOrDefaultAsync(s => s.ClinicId == clinic && s.Id == offer.ServiceId && s.Active, ct);
        if (
            service is null
            || service.EquipmentId != offer.EquipmentId
            || offer.StartsAt.AddMinutes(service.DurationMinutes) != offer.EndsAt
        )
            return false;

        var equipmentEnd = offer.EndsAt;
        if (offer.EquipmentId is Guid equipment)
        {
            var cleanup = await db
                .Equipment.Where(e =>
                    e.ClinicId == clinic && e.Id == equipment && e.Active && !e.InMaintenance
                )
                .Select(e => (int?)e.CleanupMinutes)
                .SingleOrDefaultAsync(ct);
            if (cleanup is null)
                return false;
            equipmentEnd = equipmentEnd.AddMinutes(cleanup.Value);
        }

        var staff = await (
            from link in db.PractitionerStaffLinks
            join member in db.StaffMembers
                on new { link.OrganizationId, Id = link.StaffMemberId } equals new
                {
                    member.OrganizationId,
                    member.Id,
                }
            where
                link.ClinicId == clinic
                && link.OrganizationId == offer.OrganizationId
                && link.PractitionerId == offer.PractitionerId
            select member
        )
            .AsNoTracking()
            .SingleOrDefaultAsync(ct);
        if (
            staff is not null
            && (
                !staff.Active
                || (
                    service.OccupiesPractitioner
                    && await StaffConcurrency
                        .Overlapping(db, staff, clinic, offer.StartsAt, offer.EndsAt)
                        .AnyAsync(ct)
                )
            )
        )
            return false;

        return !await SmartSchedulingRepository
            .CapacityBookings(db)
            .AnyAsync(
                a =>
                    (
                        a.StartsAt < offer.EndsAt
                        && a.EndsAt > offer.StartsAt
                        && (
                            (a.OrganizationId == offer.OrganizationId && a.PatientId == entry.PatientId)
                            || (
                                a.ClinicId == clinic
                                && service.OccupiesPractitioner
                                && a.BlocksPractitioner
                                && a.PractitionerId == offer.PractitionerId
                            )
                        )
                    )
                    || (
                        offer.EquipmentId != null
                        && a.ClinicId == clinic
                        && a.EquipmentId == offer.EquipmentId
                        && a.StartsAt < equipmentEnd
                        && a.EquipmentBusyUntilUtc > offer.StartsAt
                    ),
                ct
            );
    }
}
