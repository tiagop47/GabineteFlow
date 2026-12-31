using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Persistence.Postgres;
using GabineteFlow.Scheduling.SmartScheduling;
using GabineteFlow.Scheduling.SmartScheduling.Matching;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class SmartSchedulingRepository(ApplicationDbContext db, TimeProvider clock)
    : ISmartSchedulingRepository
{
    public async Task<PagedResult<WaitlistEntryView>> ListAsync(Guid clinic, int page, CancellationToken ct)
    {
        var query = db.WaitlistEntries.AsNoTracking().Where(e => e.ClinicId == clinic);
        var count = await query.CountAsync(ct);
        var items = await (
            from entry in query
            join patient in db.Patients
                on new { entry.OrganizationId, Id = entry.PatientId } equals new
                {
                    patient.OrganizationId,
                    patient.Id,
                }
            join service in db.Services
                on new { entry.ClinicId, Id = entry.ServiceId } equals new { service.ClinicId, service.Id }
            orderby entry.RequestedAt descending, entry.Id
            select new WaitlistEntryView(
                entry.Id,
                entry.PatientId,
                patient.Name,
                patient.Phone,
                entry.ServiceId,
                service.Name,
                entry.PreferredPractitionerId,
                null,
                entry.EarliestStart,
                entry.LatestEnd,
                entry.RequestedAt,
                entry.Status,
                entry.Version,
                entry.AppointmentId
            )
        )
            .Skip((page - 1) * 30)
            .Take(30)
            .ToListAsync(ct);
        return new PagedResult<WaitlistEntryView>(items, page, 30, count);
    }

    public async Task<int> GetServiceDurationForPatientAsync(
        Guid clinic,
        Guid organization,
        Guid patientId,
        Guid serviceId,
        CancellationToken ct
    )
    {
        return await db
                .Services.Where(s =>
                    s.ClinicId == clinic
                    && s.Id == serviceId
                    && s.Active
                    && db.Patients.Any(p => p.OrganizationId == organization && p.Id == patientId && p.Active)
                )
                .Select(s => (int?)s.DurationMinutes)
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
    }

    public Task<string?> GetActivePatientEmailAsync(
        Guid clinic,
        Guid organization,
        Guid patientId,
        CancellationToken ct
    )
    {
        return db
            .Patients.AsNoTracking()
            .Where(p => p.OrganizationId == organization && p.Id == patientId && p.Active && !p.IsAnonymized)
            .Select(p => p.Email)
            .SingleOrDefaultAsync(ct);
    }

    public async Task AddAsync(ClinicContext context, WaitlistEntry entry, CancellationToken ct)
    {
        db.WaitlistEntries.Add(entry);
        Audit(context, "Waitlist.Added", entry.Id);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" })
        {
            throw new ConflictException("O cliente já está em espera por este serviço no gabinete.");
        }
    }

    public async Task<IReadOnlyList<VacancyView>> ListVacanciesAsync(
        Guid clinic,
        Guid[] activePractitioners,
        CancellationToken ct
    )
    {
        var now = clock.GetUtcNow();
        return await Vacancies(clinic, activePractitioners, now)
            .Where(x => x.Conflict == VacancyConflict.None && x.Vacancy.StartsAt <= now.AddDays(90))
            .OrderBy(x => x.Vacancy.StartsAt)
            .ThenBy(x => x.Vacancy.Id)
            .Select(x => new VacancyView(
                x.Vacancy.Id,
                x.Vacancy.ServiceName,
                x.PractitionerName,
                x.Vacancy.StartsAt,
                x.Vacancy.EndsAt
            ))
            .Take(100)
            .ToListAsync(ct);
    }

    public async Task<AppointmentVacancy> GetVacancyAsync(
        Guid clinic,
        Guid vacancyId,
        Guid[] activePractitioners,
        CancellationToken ct
    )
    {
        var result =
            await Vacancies(clinic, activePractitioners, clock.GetUtcNow())
                .SingleOrDefaultAsync(x => x.Vacancy.Id == vacancyId, ct)
            ?? throw new NotFoundException();
        var a = result.Vacancy;
        return result.Conflict switch
        {
            VacancyConflict.None => new AppointmentVacancy(
                a.OrganizationId,
                clinic,
                a.ServiceId,
                a.PractitionerId,
                a.StartsAt,
                a.EndsAt
            ),
            VacancyConflict.TimeOrPractitioner => throw new ConflictException(
                "O horário ou o profissional já não está disponível."
            ),
            VacancyConflict.Equipment => throw new ConflictException(
                "A máquina desta vaga já não está disponível."
            ),
            _ => throw new ConflictException("Esta vaga já foi ocupada."),
        };
    }

    private enum VacancyConflict
    {
        None,
        TimeOrPractitioner,
        Occupied,
        Equipment,
    }

    private sealed class VacancyAvailability
    {
        public required Appointment Vacancy { get; init; }
        public required string PractitionerName { get; init; }
        public required VacancyConflict Conflict { get; init; }
    }

    private IQueryable<VacancyAvailability> Vacancies(
        Guid clinic,
        Guid[] activePractitioners,
        DateTimeOffset now
    )
    {
        var bookings = CapacityBookings(db).Where(a => a.ClinicId == clinic);
        return from vacancy in db.Appointments.AsNoTracking()
            join practitioner in db.Practitioners
                on new { vacancy.ClinicId, Id = vacancy.PractitionerId } equals new
                {
                    practitioner.ClinicId,
                    practitioner.Id,
                }
            where vacancy.ClinicId == clinic && vacancy.Status == AppointmentStatus.Cancelled
            let cleanup = db
                .Equipment.Where(e =>
                    e.ClinicId == clinic && e.Id == vacancy.EquipmentId && e.Active && !e.InMaintenance
                )
                .Select(e => (int?)e.CleanupMinutes)
                .SingleOrDefault()
            let practitionerBusy = db.Services.Any(s =>
                s.ClinicId == clinic && s.Id == vacancy.ServiceId && s.OccupiesPractitioner
            )
                && bookings.Any(a =>
                    a.BlocksPractitioner
                    && a.PractitionerId == vacancy.PractitionerId
                    && a.StartsAt < vacancy.EndsAt
                    && a.EndsAt > vacancy.StartsAt
                )
            let machineBusy = vacancy.EquipmentId != null
                && bookings.Any(a =>
                    a.EquipmentId == vacancy.EquipmentId
                    && a.StartsAt < vacancy.EndsAt.AddMinutes(cleanup ?? 0)
                    && a.EquipmentBusyUntilUtc > vacancy.StartsAt
                )
            select new VacancyAvailability
            {
                Vacancy = vacancy,
                PractitionerName = practitioner.Name,
                Conflict =
                    vacancy.StartsAt < now
                    || !practitioner.Active
                    || !activePractitioners.Contains(practitioner.Id)
                        ? VacancyConflict.TimeOrPractitioner
                    : practitionerBusy ? VacancyConflict.Occupied
                    : vacancy.EquipmentId != null && cleanup == null ? VacancyConflict.Equipment
                    : machineBusy ? VacancyConflict.Occupied
                    : VacancyConflict.None,
            };
    }

    public async Task<IReadOnlyList<WaitlistCandidateDetails>> ListCandidatesAsync(
        AppointmentVacancy vacancy,
        CancellationToken ct
    )
    {
        var clinic = vacancy.ClinicId;
        var bookings = CapacityBookings(db);
        return await (
            from entry in db.WaitlistEntries.AsNoTracking()
            join service in db.Services
                on new { entry.ClinicId, Id = entry.ServiceId } equals new { service.ClinicId, service.Id }
            join patient in db.Patients
                on new { entry.OrganizationId, Id = entry.PatientId } equals new
                {
                    patient.OrganizationId,
                    patient.Id,
                }
            let start = entry.EarliestStart > vacancy.StartsAt ? entry.EarliestStart : vacancy.StartsAt
            let end = start.AddMinutes(service.DurationMinutes)
            let cleanup = db
                .Equipment.Where(e =>
                    e.ClinicId == clinic && e.Id == service.EquipmentId && e.Active && !e.InMaintenance
                )
                .Select(e => (int?)e.CleanupMinutes)
                .SingleOrDefault()
            where
                entry.ClinicId == clinic
                && entry.OrganizationId == vacancy.OrganizationId
                && entry.Status == "Waiting"
                && entry.ServiceId == vacancy.ServiceId
                && service.Active
                && patient.Active
                && (service.EquipmentId == null || cleanup != null)
                && entry.EarliestStart < vacancy.EndsAt
                && entry.LatestEnd > vacancy.StartsAt
                && (
                    entry.PreferredPractitionerId == null
                    || entry.PreferredPractitionerId == vacancy.PractitionerId
                )
                && !bookings.Any(a =>
                    (
                        a.OrganizationId == vacancy.OrganizationId
                        && a.PatientId == entry.PatientId
                        && a.StartsAt < end
                        && a.EndsAt > start
                    )
                    || (
                        service.EquipmentId != null
                        && a.ClinicId == clinic
                        && a.EquipmentId == service.EquipmentId
                        && a.StartsAt < end.AddMinutes(cleanup ?? 0)
                        && a.EquipmentBusyUntilUtc > start
                    )
                )
            orderby entry.RequestedAt, entry.Id
            select new WaitlistCandidateDetails(
                entry,
                service.DurationMinutes,
                service.EquipmentId,
                patient.Name,
                patient.Phone,
                patient.Email
            )
        )
            .Take(200)
            .ToListAsync(ct);
    }

    // Patients occupy time across the organization. Practitioner and equipment checks are clinic-scoped.
    internal static IQueryable<Appointment> CapacityBookings(ApplicationDbContext db)
    {
        return db.Appointments.Where(a =>
            !a.PendingApproval
            && (
                a.Status == AppointmentStatus.Scheduled
                || a.Status == AppointmentStatus.Confirmed
                || a.Status == AppointmentStatus.Completed
            )
        );
    }

    public Task<Guid?> GetAppointmentEquipmentAsync(Guid clinic, Guid appointmentId, CancellationToken ct)
    {
        return db
            .Appointments.Where(a => a.ClinicId == clinic && a.Id == appointmentId)
            .Select(a => a.EquipmentId)
            .SingleAsync(ct);
    }

    public async Task<CreatedAppointment> ApproveAtomicallyAsync(
        ClinicContext context,
        Guid entryId,
        Guid vacancyId,
        int version,
        Func<WaitlistEntry, CancellationToken, Task<CreatedAppointment>> schedule,
        CancellationToken ct
    )
    {
        // AppointmentRepository joins the current transaction on this scoped ApplicationDbContext.
        // Disposal rolls back even if scheduling saved changes before a later check failed.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var clinic = context.ClinicId;
        await AvailabilityRepository.LockClinicAsync(db, clinic, ct);
        await WaitlistOfferQueries.LockOffersAsync(db, clinic, ct);
        var entry = await LockedEntry(clinic, entryId, version, ct);
        CreatedAppointment result;
        try
        {
            result = await schedule(entry, ct);
        }
        catch (Exception ex)
            when (ex is PostgresException { SqlState: "55P03" }
                || ex is DbUpdateException { InnerException: PostgresException { SqlState: "55P03" } }
            )
        {
            throw new ConflictException(
                "A agenda está ocupada por outra operação. Atualize e tente novamente."
            );
        }

        // A replayed waitlist:{entryId} key may resolve to a booking cancelled after the fact.
        // AsNoTracking forces fresh values under the row lock even if a stale entity is tracked.
        var booked = await db
            .Appointments.AsNoTracking()
            .Where(a => a.ClinicId == clinic && a.Id == result.Appointment.Id)
            .ForUpdate()
            .SingleAsync(ct);
        if (
            booked.PendingApproval
            || booked.Status
                is not (
                    AppointmentStatus.Scheduled
                    or AppointmentStatus.Confirmed
                    or AppointmentStatus.Completed
                )
        )
        {
            throw new ConflictException("A sugestão deixou de estar disponível. Atualize as vagas.");
        }

        entry.Book(booked.Id);
        await WaitlistOfferQueries.ExpirePendingAsync(
            db,
            clinic,
            entry.Id,
            null,
            booked,
            vacancyId,
            clock.GetUtcNow(),
            ct
        );
        Audit(context, "Waitlist.Booked", entry.Id);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    public async Task CancelAsync(ClinicContext context, Guid id, int version, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var clinic = context.ClinicId;
        await WaitlistOfferQueries.LockOffersAsync(db, clinic, ct);
        var entry = await LockedEntry(clinic, id, version, ct);
        entry.Cancel();
        await WaitlistOfferQueries.ExpirePendingAsync(
            db,
            clinic,
            id,
            null,
            null,
            null,
            clock.GetUtcNow(),
            ct
        );
        Audit(context, "Waitlist.Cancelled", id);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private async Task<WaitlistEntry> LockedEntry(Guid clinic, Guid id, int version, CancellationToken ct)
    {
        var entry = await WaitlistOfferQueries.LockEntryAsync(db, clinic, id, ct);
        if (entry.Version != version)
        {
            throw new StaleVersionException();
        }

        if (entry.Status != "Waiting")
        {
            throw new ConflictException("Esta entrada já foi tratada.");
        }

        return entry;
    }

    public async Task<IReadOnlyList<WaitlistOfferDetails>> ListOffersAsync(
        Guid clinic,
        Guid? vacancyId,
        CancellationToken ct,
        bool pendingOnly = false
    )
    {
        var query = db.WaitlistOffers.Where(x => x.ClinicId == clinic);
        if (vacancyId.HasValue)
            query = query.Where(x => x.VacancyId == vacancyId);
        if (pendingOnly)
        {
            var now = clock.GetUtcNow();
            query = query.Where(x => x.Status == "Pending" && x.ExpiresAtUtc > now);
        }
        return await WaitlistOfferQueries.Details(db, clinic, query).ToListAsync(ct);
    }

    public async Task<WaitlistOfferDetails> CreateOfferAsync(
        ClinicContext context,
        Guid entryId,
        int version,
        Func<WaitlistEntry, CancellationToken, Task<WaitlistOffer>> create,
        CancellationToken ct
    )
    {
        var clinic = context.ClinicId;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AvailabilityRepository.LockClinicAsync(db, clinic, ct);
        await WaitlistOfferQueries.LockOffersAsync(db, clinic, ct);
        var entry = await LockedEntry(clinic, entryId, version, ct);
        var offer = await create(entry, ct);
        var previous = await db
            .WaitlistOffers.ForUpdate()
            .SingleOrDefaultAsync(
                x =>
                    x.ClinicId == clinic
                    && x.WaitlistEntryId == entryId
                    && x.PractitionerId == offer.PractitionerId
                    && x.StartsAt == offer.StartsAt
                    && x.Status == "Pending",
                ct
            );
        if (previous is not null)
        {
            var now = clock.GetUtcNow();
            if (!previous.HasElapsed(now))
                throw new ConflictException("Já existe uma oferta pendente para esta vaga e este cliente.");
            previous.Expire(now);
            // Free the partial unique index before inserting the replacement in the same transaction.
            await db.SaveChangesAsync(ct);
        }

        db.WaitlistOffers.Add(offer);
        Audit(context, "WaitlistOffer.Created", offer.Id);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" })
        {
            throw new ConflictException("Já existe uma oferta pendente para esta vaga e este cliente.");
        }

        var details = await WaitlistOfferQueries
            .Details(db, clinic, db.WaitlistOffers.Where(o => o.Id == offer.Id))
            .SingleAsync(ct);
        await transaction.CommitAsync(ct);
        // Delivery takes place outside this transaction. It must observe any intervening action.
        db.Entry(offer).State = EntityState.Detached;
        return details;
    }

    public async Task<WaitlistOffer> RecordDeliveryAsync(
        Guid clinic,
        Guid offerId,
        Action<WaitlistOffer> record,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var offer = await WaitlistOfferQueries.LockOfferAsync(db, clinic, offerId, ct);
        record(offer);
        await db.SaveChangesAsync(ct);
        // Keep the response consistent with the precision PostgreSQL stored for EmailSentAtUtc.
        await db.Entry(offer).ReloadAsync(ct);
        await transaction.CommitAsync(ct);
        return offer;
    }

    public async Task CancelOfferAsync(ClinicContext context, Guid offerId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var offer = await WaitlistOfferQueries.LockOfferAsync(db, context.ClinicId, offerId, ct);
        if (offer.EffectiveStatus(clock.GetUtcNow()) == "Expired")
            throw new ConflictException("Esta oferta de vaga expirou.");
        offer.Cancel();
        Audit(context, "WaitlistOffer.Cancelled", offerId);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private void Audit(ClinicContext context, string action, Guid id)
    {
        db.AuditEntries.Add(new AuditEntry(context.ClinicId, context.ActorId, action, id, clock.GetUtcNow()));
    }
}
