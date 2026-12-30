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
        var bookings = CapacityBookings().Where(a => a.ClinicId == clinic);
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
        var bookings = CapacityBookings();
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
                patient.Phone
            )
        )
            .Take(200)
            .ToListAsync(ct);
    }

    // Patients occupy time across the organization. Practitioner and equipment checks are clinic-scoped.
    private IQueryable<Appointment> CapacityBookings()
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
        int version,
        Func<WaitlistEntry, CancellationToken, Task<CreatedAppointment>> schedule,
        CancellationToken ct
    )
    {
        // AppointmentRepository joins the current transaction on this scoped ApplicationDbContext.
        // Disposal rolls back even if scheduling saved changes before a later check failed.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var entry = await LockedEntry(context.ClinicId, entryId, version, ct);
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

        entry.Book(result.Appointment.Id);
        Audit(context, "Waitlist.Booked", entry.Id);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    public async Task CancelAsync(ClinicContext context, Guid id, int version, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var entry = await LockedEntry(context.ClinicId, id, version, ct);
        entry.Cancel();
        Audit(context, "Waitlist.Cancelled", id);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private async Task<WaitlistEntry> LockedEntry(Guid clinic, Guid id, int version, CancellationToken ct)
    {
        // Bound lock waits even when a client keeps a competing transaction open.
        await db.Database.LockTimeoutAsync(TimeSpan.FromSeconds(3), ct);
        try
        {
            await db.Database.AdvisoryLockAsync($"waitlist:{clinic}:{id}", ct);
        }
        catch (PostgresException ex) when (ex.SqlState == "55P03")
        {
            throw new ConflictException(
                "A entrada está a ser tratada por outra pessoa. Atualize e tente novamente."
            );
        }

        var entry =
            await db.WaitlistEntries.SingleOrDefaultAsync(e => e.ClinicId == clinic && e.Id == id, ct)
            ?? throw new NotFoundException();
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

    private void Audit(ClinicContext context, string action, Guid id)
    {
        db.AuditEntries.Add(new AuditEntry(context.ClinicId, context.ActorId, action, id, clock.GetUtcNow()));
    }
}
