using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Services;
using GabineteFlow.Scheduling.SmartScheduling;
using GabineteFlow.Scheduling.SmartScheduling.Matching;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

/// <summary>Reception use cases. The API enforces roles; this service also verifies the current company license.</summary>
public sealed class SmartSchedulingService(
    ApplicationDbContext db,
    IClinicApplicationService appointments,
    IClinicRepository repository,
    WaitlistMatcher matcher,
    TimeProvider clock,
    IOrganizationModules modules
) : ISmartSchedulingService
{
    public async Task<PagedResult<WaitlistEntryView>> ListAsync(Guid clinic, int page, CancellationToken ct)
    {
        await LicensedOrganizationAsync(clinic, ct);
        if (page is < 1 or > 10000)
            throw new DomainException("Página inválida.");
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
        return new(items, page, 30, count);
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
            throw new NotFoundException();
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
            throw new DomainException("O intervalo é demasiado curto para o serviço.");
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
        return new(entry.Id, entry.Version);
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

    private async Task<IReadOnlyList<WaitlistSuggestion>> MatchAsync(
        AppointmentVacancy vacancy,
        CancellationToken ct
    )
    {
        var clinic = vacancy.ClinicId;
        var candidates = await BookableCandidatesAsync(vacancy, clinic, ct);
        var matches = matcher.FindMatches(
            new(
                vacancy.OrganizationId,
                new HashSet<Guid> { clinic },
                new HashSet<string> { SmartSchedulingModule.Code }
            ),
            vacancy,
            candidates.Select(c => new WaitlistCandidate(
                c.EntryId,
                c.OrganizationId,
                c.PatientId,
                c.ServiceId,
                c.DurationMinutes,
                new HashSet<Guid> { clinic },
                c.PreferredPractitionerId,
                [new(c.EarliestStart, c.LatestEnd)],
                c.RequestedAt
            )),
            clock.GetUtcNow()
        );
        var result = new List<WaitlistSuggestion>();
        foreach (var match in matches)
        {
            var candidate = candidates.Single(c => c.EntryId == match.EntryId);
            result.Add(
                new(
                    match.EntryId,
                    candidate.Version,
                    candidate.Name,
                    candidate.Phone,
                    match.StartsAt,
                    match.EndsAt,
                    vacancy.ServiceId,
                    vacancy.PractitionerId,
                    candidate.ServiceEquipmentId
                )
            );
        }
        return result;
    }

    // Waiting entries that fit the vacancy window and collide with no booked appointment.
    private async Task<List<WaitlistCandidateRow>> BookableCandidatesAsync(
        AppointmentVacancy vacancy,
        Guid clinic,
        CancellationToken ct
    )
    {
        var eligible = await EligibleCandidates(vacancy, clinic).ToListAsync(ct);
        if (eligible.Count == 0)
        {
            return [];
        }
        var conflicts = await BookingConflictsAsync(eligible, vacancy, clinic, ct);
        return eligible
            .Where(c => !ConflictsWithBooking(c, conflicts, vacancy))
            .OrderBy(c => c.RequestedAt)
            .ThenBy(c => c.EntryId)
            .Take(200)
            .ToList();
    }

    // Booked appointments that can overlap a proposed session of any candidate.
    private async Task<IReadOnlyList<BookingConflict>> BookingConflictsAsync(
        IReadOnlyList<WaitlistCandidateRow> candidates,
        AppointmentVacancy vacancy,
        Guid clinic,
        CancellationToken ct
    )
    {
        var patientIds = candidates.Select(c => c.PatientId).Distinct().ToArray();
        var equipmentIds = candidates.Select(c => c.ServiceEquipmentId).OfType<Guid>().Distinct().ToArray();
        var windowEnd = vacancy.EndsAt.AddMinutes(
            GabineteFlow.Domain.Rules.MaxDurationMinutes + Equipment.MaxCleanupMinutes
        );
        return await db
            .Appointments.AsNoTracking()
            .Where(a =>
                a.Status != AppointmentStatus.Cancelled
                && a.Status != AppointmentStatus.NoShow
                && a.EndsAt > vacancy.StartsAt
                && a.StartsAt < windowEnd
                && (
                    (a.OrganizationId == vacancy.OrganizationId && patientIds.Contains(a.PatientId))
                    || (
                        equipmentIds.Length > 0
                        && a.ClinicId == clinic
                        && a.EquipmentId.HasValue
                        && equipmentIds.Contains(a.EquipmentId.Value)
                    )
                )
            )
            .Select(a => new BookingConflict(
                a.OrganizationId,
                a.PatientId,
                a.ClinicId,
                a.EquipmentId,
                a.PendingApproval,
                a.StartsAt,
                a.EndsAt,
                a.EquipmentBusyUntilUtc
            ))
            .ToListAsync(ct);
    }

    // The patient may not already occupy the proposed interval; the machine stays busy through its cleanup.
    private static bool ConflictsWithBooking(
        WaitlistCandidateRow candidate,
        IReadOnlyList<BookingConflict> conflicts,
        AppointmentVacancy vacancy
    )
    {
        var patientBusy = conflicts.Any(a =>
            a.OrganizationId == vacancy.OrganizationId
            && a.PatientId == candidate.PatientId
            && a.StartsAt < candidate.End
            && a.EndsAt > candidate.Start
        );
        var machineBusy =
            candidate.ServiceEquipmentId is { } equipment
            && conflicts.Any(a =>
                a.ClinicId == vacancy.ClinicId
                && a.EquipmentId == equipment
                && !a.PendingApproval
                && a.StartsAt < candidate.End.AddMinutes(candidate.CleanupMinutes ?? 0)
                && a.EquipmentBusyUntilUtc > candidate.Start
            );
        return patientBusy || machineBusy;
    }

    private sealed record BookingConflict(
        Guid OrganizationId,
        Guid PatientId,
        Guid ClinicId,
        Guid? EquipmentId,
        bool PendingApproval,
        DateTimeOffset StartsAt,
        DateTimeOffset EndsAt,
        DateTimeOffset? EquipmentBusyUntilUtc
    );

    private IQueryable<WaitlistCandidateRow> EligibleCandidates(AppointmentVacancy vacancy, Guid clinic)
    {
        return from entry in db.WaitlistEntries.AsNoTracking()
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
            select new WaitlistCandidateRow(
                entry.Id,
                entry.OrganizationId,
                entry.PatientId,
                entry.ServiceId,
                entry.PreferredPractitionerId,
                entry.EarliestStart,
                entry.LatestEnd,
                entry.RequestedAt,
                entry.Version,
                service.DurationMinutes,
                service.EquipmentId,
                patient.Name,
                patient.Phone,
                start,
                end,
                cleanup
            );
    }

    private sealed record WaitlistCandidateRow(
        Guid EntryId,
        Guid OrganizationId,
        Guid PatientId,
        Guid ServiceId,
        Guid? PreferredPractitionerId,
        DateTimeOffset EarliestStart,
        DateTimeOffset LatestEnd,
        DateTimeOffset RequestedAt,
        int Version,
        int DurationMinutes,
        Guid? ServiceEquipmentId,
        string Name,
        string? Phone,
        DateTimeOffset Start,
        DateTimeOffset End,
        int? CleanupMinutes
    );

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
                new(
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
            throw new StaleVersionException();
        if (entry.Status != "Waiting")
            throw new ConflictException("Esta entrada já foi tratada.");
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
        await EnsureVacancyBookableAsync(clinic, a, ct);
        return new(a.OrganizationId, clinic, a.ServiceId, a.PractitionerId, a.StartsAt, a.EndsAt);
    }

    private async Task EnsureVacancyBookableAsync(Guid clinic, Appointment a, CancellationToken ct)
    {
        if (
            a.StartsAt < clock.GetUtcNow()
            || !(await repository.ListPractitionersAsync(clinic, ct)).Any(p =>
                p.Id == a.PractitionerId && p.Active
            )
        )
            throw new ConflictException("O horário ou o profissional já não está disponível.");
        if (await PractitionerSlotTakenAsync(clinic, a, ct))
            throw new ConflictException("Esta vaga já foi ocupada.");
        if (a.EquipmentId is Guid equipmentId)
            await EnsureMachineFreeAsync(clinic, a, equipmentId, ct);
    }

    private async Task<bool> PractitionerSlotTakenAsync(Guid clinic, Appointment a, CancellationToken ct) =>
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
        );

    private async Task EnsureMachineFreeAsync(
        Guid clinic,
        Appointment a,
        Guid equipmentId,
        CancellationToken ct
    )
    {
        var cleanup = await db
            .Equipment.AsNoTracking()
            .Where(e => e.ClinicId == clinic && e.Id == equipmentId && e.Active && !e.InMaintenance)
            .Select(e => (int?)e.CleanupMinutes)
            .SingleOrDefaultAsync(ct);
        if (cleanup is null)
            throw new ConflictException("A máquina desta vaga já não está disponível.");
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
            throw new ConflictException("Esta vaga já foi ocupada.");
    }

    private IQueryable<Appointment> MachineBookings(Guid clinic) =>
        db.Appointments.Where(a =>
            a.ClinicId == clinic
            && !a.PendingApproval
            && (
                a.Status == AppointmentStatus.Scheduled
                || a.Status == AppointmentStatus.Confirmed
                || a.Status == AppointmentStatus.Completed
            )
        );

    private void Audit(ClinicContext context, string action, Guid id) =>
        db.AuditEntries.Add(new(context.ClinicId, context.ActorId, action, id, clock.GetUtcNow()));

    private async Task<Guid> LicensedOrganizationAsync(Guid clinic, CancellationToken ct)
    {
        var organization = await repository.GetOrganizationIdAsync(clinic, ct);
        if (!await modules.HasModuleAsync(organization, SmartSchedulingModule.Code, ct))
            throw new NotFoundException();
        return organization;
    }
}
