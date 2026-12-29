using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Persistence.Postgres;
using GabineteFlow.Scheduling.Services;
using GabineteFlow.Scheduling.SmartScheduling;
using GabineteFlow.Scheduling.SmartScheduling.Matching;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

/// <summary>Reception use cases. The API enforces roles; this service also verifies the current company license.</summary>
public sealed class SmartSchedulingService(
    ApplicationDbContext db,
    IAppointmentApplicationService appointments,
    IWorkspaceCatalogRepository repository,
    WaitlistMatcher matcher,
    TimeProvider clock,
    IOrganizationModules modules
) : ISmartSchedulingService
{
    public async Task<PagedResult<WaitlistEntryView>> ListAsync(Guid clinic, int page, CancellationToken ct)
    {
        await LicensedOrganizationAsync(clinic, ct);
        if (page is < 1 or > 10000)
        {
            throw new DomainException("Página inválida.");
        }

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

    public async Task<CreatedResourceView> AddAsync(
        ClinicContext context,
        AddWaitlistEntry request,
        CancellationToken ct
    )
    {
        var organization = await LicensedOrganizationAsync(context.ClinicId, ct);
        var patient =
            await db.Patients.SingleOrDefaultAsync(
                p => p.OrganizationId == organization && p.Id == request.PatientId && p.Active,
                ct
            ) ?? throw new NotFoundException();
        var service =
            await db.Services.SingleOrDefaultAsync(
                s => s.ClinicId == context.ClinicId && s.Id == request.ServiceId && s.Active,
                ct
            ) ?? throw new NotFoundException();
        if (
            request.PreferredPractitionerId is Guid person
            && !(await repository.ListPractitionersAsync(context.ClinicId, ct)).Any(p =>
                p.Id == person && p.Active
            )
        )
        {
            throw new NotFoundException();
        }

        var entry = new WaitlistEntry(
            context.ClinicId,
            organization,
            patient.Id,
            service.Id,
            request.PreferredPractitionerId,
            AppointmentApplication.ParseInstant(request.EarliestStart),
            AppointmentApplication.ParseInstant(request.LatestEnd),
            clock.GetUtcNow()
        );
        if (entry.LatestEnd - entry.EarliestStart < TimeSpan.FromMinutes(service.DurationMinutes))
        {
            throw new DomainException("O intervalo é demasiado curto para o serviço.");
        }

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

        return new CreatedResourceView(entry.Id, entry.Version);
    }

    public async Task<IReadOnlyList<VacancyView>> VacanciesAsync(Guid clinic, CancellationToken ct)
    {
        await LicensedOrganizationAsync(clinic, ct);
        var now = clock.GetUtcNow();
        var activePeople = (await repository.ListPractitionersAsync(clinic, ct))
            .Where(p => p.Active)
            .Select(p => p.Id)
            .ToArray();
        var machineBookings = MachineBookings(clinic);
        return await (
            from vacancy in db.Appointments.AsNoTracking()
            join practitioner in db.Practitioners on vacancy.PractitionerId equals practitioner.Id
            let cleanup = db
                .Equipment.Where(e =>
                    e.ClinicId == clinic && e.Id == vacancy.EquipmentId && e.Active && !e.InMaintenance
                )
                .Select(e => (int?)e.CleanupMinutes)
                .SingleOrDefault()
            where
                vacancy.ClinicId == clinic
                && vacancy.Status == AppointmentStatus.Cancelled
                && vacancy.StartsAt >= now
                && vacancy.StartsAt <= now.AddDays(90)
                && practitioner.Active
                && activePeople.Contains(practitioner.Id)
                && (
                    vacancy.EquipmentId == null
                    || (
                        cleanup != null
                        && !machineBookings.Any(other =>
                            other.EquipmentId == vacancy.EquipmentId
                            && other.StartsAt < vacancy.EndsAt.AddMinutes(cleanup ?? 0)
                            && other.EquipmentBusyUntilUtc > vacancy.StartsAt
                        )
                    )
                )
                && (
                    !db.Services.Any(s =>
                        s.ClinicId == clinic && s.Id == vacancy.ServiceId && s.OccupiesPractitioner
                    )
                    || !db.Appointments.Any(a =>
                        a.ClinicId == clinic
                        && a.BlocksPractitioner
                        && a.PractitionerId == vacancy.PractitionerId
                        && a.Status != AppointmentStatus.Cancelled
                        && a.Status != AppointmentStatus.NoShow
                        && a.StartsAt < vacancy.EndsAt
                        && a.EndsAt > vacancy.StartsAt
                    )
                )
            orderby vacancy.StartsAt, vacancy.Id
            select new VacancyView(
                vacancy.Id,
                vacancy.ServiceName,
                practitioner.Name,
                vacancy.StartsAt,
                vacancy.EndsAt
            )
        )
            .Take(100)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<WaitlistSuggestion>> SuggestionsAsync(
        Guid clinic,
        Guid vacancyId,
        CancellationToken ct
    )
    {
        await LicensedOrganizationAsync(clinic, ct);
        var vacancy = await VacancyAsync(clinic, vacancyId, ct);
        return await MatchAsync(vacancy, ct);
    }

    public async Task<CreatedAppointment> ApproveAsync(
        ClinicContext context,
        Guid id,
        ApproveWaitlistSuggestion request,
        CancellationToken ct
    )
    {
        await LicensedOrganizationAsync(context.ClinicId, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var entry = await LockedEntry(context.ClinicId, id, request.Version, ct);
        var vacancy = await VacancyAsync(context.ClinicId, request.VacancyId, ct);
        var suggestion =
            (await MatchAsync(vacancy, ct)).SingleOrDefault(s => s.EntryId == id)
            ?? throw new ConflictException("A sugestão deixou de estar disponível. Atualize as vagas.");
        request.EnsureMatches(
            suggestion.StartsAt,
            suggestion.EndsAt,
            suggestion.ServiceId,
            suggestion.PractitionerId,
            suggestion.EquipmentId
        );
        CreatedAppointment result;
        try
        {
            result = await appointments.ScheduleAsync(
                context,
                new ScheduleAppointment(
                    entry.PatientId,
                    entry.ServiceId,
                    vacancy.PractitionerId,
                    suggestion.StartsAt.ToString("O")
                ),
                $"waitlist:{entry.Id}",
                ct
            );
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
        catch (Exception ex) when (ex is NotFoundException or DomainException)
        {
            throw new ConflictException("A sugestão deixou de estar disponível. Atualize as vagas.");
        }

        // Scheduling reads the catalogue again and writes inside this transaction.
        var booked = result.Appointment;
        var equipmentId = await db
            .Appointments.Where(a => a.ClinicId == context.ClinicId && a.Id == booked.Id)
            .Select(a => a.EquipmentId)
            .SingleAsync(ct);
        request.EnsureMatches(
            booked.StartsAt,
            booked.EndsAt,
            booked.ServiceId,
            booked.PractitionerId,
            equipmentId
        );
        entry.Book(result.Appointment.Id);
        Audit(context, "Waitlist.Booked", entry.Id);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    public async Task CancelAsync(ClinicContext context, Guid id, int version, CancellationToken ct)
    {
        await LicensedOrganizationAsync(context.ClinicId, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var entry = await LockedEntry(context.ClinicId, id, version, ct);
        entry.Cancel();
        Audit(context, "Waitlist.Cancelled", id);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private async Task<IReadOnlyList<WaitlistSuggestion>> MatchAsync(
        AppointmentVacancy vacancy,
        CancellationToken ct
    )
    {
        var clinic = vacancy.ClinicId;
        var candidates = await (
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
                && !db.Appointments.Any(a =>
                    a.Status != AppointmentStatus.Cancelled
                    && a.Status != AppointmentStatus.NoShow
                    && (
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
                            && !a.PendingApproval
                            && a.StartsAt < end.AddMinutes(cleanup ?? 0)
                            && a.EquipmentBusyUntilUtc > start
                        )
                    )
                )
            orderby entry.RequestedAt, entry.Id
            select new
            {
                Entry = entry,
                service.DurationMinutes,
                service.EquipmentId,
                patient.Name,
                patient.Phone,
            }
        )
            .Take(200)
            .ToListAsync(ct);
        var matches = matcher.FindMatches(
            new SmartSchedulingContext(
                vacancy.OrganizationId,
                new HashSet<Guid> { clinic },
                new HashSet<string> { SmartSchedulingModule.Code }
            ),
            vacancy,
            candidates.Select(c => new WaitlistCandidate(
                c.Entry.Id,
                c.Entry.OrganizationId,
                c.Entry.PatientId,
                c.Entry.ServiceId,
                c.DurationMinutes,
                new HashSet<Guid> { clinic },
                c.Entry.PreferredPractitionerId,
                [new AvailabilityWindow(c.Entry.EarliestStart, c.Entry.LatestEnd)],
                c.Entry.RequestedAt
            )),
            clock.GetUtcNow()
        );
        var result = new List<WaitlistSuggestion>();
        foreach (var match in matches)
        {
            var candidate = candidates.Single(c => c.Entry.Id == match.EntryId);
            result.Add(
                new WaitlistSuggestion(
                    match.EntryId,
                    candidate.Entry.Version,
                    candidate.Name,
                    candidate.Phone,
                    match.StartsAt,
                    match.EndsAt,
                    vacancy.ServiceId,
                    vacancy.PractitionerId,
                    candidate.EquipmentId
                )
            );
        }

        return result;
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

    private async Task<AppointmentVacancy> VacancyAsync(Guid clinic, Guid id, CancellationToken ct)
    {
        var a =
            await db
                .Appointments.AsNoTracking()
                .SingleOrDefaultAsync(
                    a => a.ClinicId == clinic && a.Id == id && a.Status == AppointmentStatus.Cancelled,
                    ct
                )
            ?? throw new NotFoundException();
        if (
            a.StartsAt < clock.GetUtcNow()
            || !(await repository.ListPractitionersAsync(clinic, ct)).Any(p =>
                p.Id == a.PractitionerId && p.Active
            )
        )
        {
            throw new ConflictException("O horário ou o profissional já não está disponível.");
        }

        if (
            await db.Services.AnyAsync(
                s => s.ClinicId == clinic && s.Id == a.ServiceId && s.OccupiesPractitioner,
                ct
            )
            && await db.Appointments.AnyAsync(
                other =>
                    other.ClinicId == clinic
                    && other.BlocksPractitioner
                    && other.PractitionerId == a.PractitionerId
                    && other.Status != AppointmentStatus.Cancelled
                    && other.Status != AppointmentStatus.NoShow
                    && other.StartsAt < a.EndsAt
                    && other.EndsAt > a.StartsAt,
                ct
            )
        )
        {
            throw new ConflictException("Esta vaga já foi ocupada.");
        }

        if (a.EquipmentId is Guid equipmentId)
        {
            var cleanup = await db
                .Equipment.AsNoTracking()
                .Where(e => e.ClinicId == clinic && e.Id == equipmentId && e.Active && !e.InMaintenance)
                .Select(e => (int?)e.CleanupMinutes)
                .SingleOrDefaultAsync(ct);
            if (cleanup is null)
            {
                throw new ConflictException("A máquina desta vaga já não está disponível.");
            }

            if (
                await MachineBookings(clinic)
                    .AnyAsync(
                        other =>
                            other.EquipmentId == equipmentId
                            && other.StartsAt < a.EndsAt.AddMinutes(cleanup.Value)
                            && other.EquipmentBusyUntilUtc > a.StartsAt,
                        ct
                    )
            )
            {
                throw new ConflictException("Esta vaga já foi ocupada.");
            }
        }

        return new AppointmentVacancy(
            a.OrganizationId,
            clinic,
            a.ServiceId,
            a.PractitionerId,
            a.StartsAt,
            a.EndsAt
        );
    }

    private IQueryable<Appointment> MachineBookings(Guid clinic)
    {
        return db.Appointments.Where(a =>
            a.ClinicId == clinic
            && !a.PendingApproval
            && (
                a.Status == AppointmentStatus.Scheduled
                || a.Status == AppointmentStatus.Confirmed
                || a.Status == AppointmentStatus.Completed
            )
        );
    }

    private void Audit(ClinicContext context, string action, Guid id)
    {
        db.AuditEntries.Add(new AuditEntry(context.ClinicId, context.ActorId, action, id, clock.GetUtcNow()));
    }

    private async Task<Guid> LicensedOrganizationAsync(Guid clinic, CancellationToken ct)
    {
        var organization = await repository.GetOrganizationIdAsync(clinic, ct);
        if (!await modules.HasModuleAsync(organization, SmartSchedulingModule.Code, ct))
        {
            throw new NotFoundException();
        }

        return organization;
    }
}
