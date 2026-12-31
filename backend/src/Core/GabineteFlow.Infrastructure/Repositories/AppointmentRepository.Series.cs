using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Persistence.Postgres;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed partial class AppointmentRepository
{
    private const string SeriesOverlap = "Este horário sobrepõe-se a outro horário da série.";
    private const string SeriesSlotUnavailable = "Horário indisponível.";
    private const int MaxSeriesSlots = 24;

    public async Task<AppointmentSeriesPreviewResponse> PreviewAppointmentSeriesAsync(
        ClinicContext context,
        AppointmentSeriesPlan plan,
        CancellationToken ct
    )
    {
        EnsureSeriesSize(plan.StartsAt);
        if (access?.OwnAgendaOnly == true && plan.PractitionerId != access.PractitionerId)
            throw new NotFoundException();

        var clinic = context.ClinicId;
        var patient = await GetPatientAsync(clinic, plan.PatientId, ct) ?? throw new NotFoundException();
        var service = await GetServiceAsync(clinic, plan.ServiceId, ct) ?? throw new NotFoundException();
        var practitioner =
            await GetPractitionerAsync(clinic, plan.PractitionerId, ct) ?? throw new NotFoundException();
        var staff = await (
            from link in db.PractitionerStaffLinks.AsNoTracking()
            where link.ClinicId == clinic && link.PractitionerId == plan.PractitionerId
            join member in db.StaffMembers.AsNoTracking()
                on new { link.OrganizationId, Id = link.StaffMemberId } equals new
                {
                    member.OrganizationId,
                    member.Id,
                }
            select member
        ).SingleOrDefaultAsync(ct);
        var participants = new BookingParticipants(patient, service, practitioner, staff);
        var conflict = ParticipantConflict(participants);
        var duration = plan.DurationMinutes ?? service.DurationMinutes;
        var cleanup = 0;
        if (conflict is null)
        {
            try
            {
                cleanup = await EquipmentBooking.GetCleanupMinutesAsync(db, clinic, service.EquipmentId, ct);
            }
            catch (ConflictException ex)
            {
                conflict = ex.Message;
            }
        }

        var schedule = await db
            .PractitionerAvailability.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == clinic && x.PractitionerId == plan.PractitionerId, ct);
        var overlaps = SeriesOverlaps(plan.StartsAt, duration + cleanup);
        var slots = new AppointmentSeriesSlotPreview[plan.StartsAt.Count];
        for (var i = 0; i < slots.Length; i++)
        {
            var start = plan.StartsAt[i];
            var end = start.AddMinutes(duration);
            var reason =
                conflict
                ?? (overlaps[i] ? SeriesOverlap : null)
                ?? await BookingConflictAsync(
                    participants,
                    start,
                    end,
                    cleanup,
                    ct,
                    access?.OwnAgendaOnly == true
                );
            if (reason is not null)
                slots[i] = new(i, start, end, "Conflict", reason);
            else if (schedule is not null && !schedule.Allows(start, end))
                slots[i] = new(i, start, end, "Warning", "Fora do horário habitual do profissional.");
            else
                slots[i] = new(i, start, end, "Available", null);
        }
        return new(duration, service.Price, slots.All(slot => slot.Status != "Conflict"), slots);
    }

    private string? ParticipantConflict(BookingParticipants participants)
    {
        var (patient, service, practitioner, staff) = participants;
        // A linked but inactive team member is a conflict. An unlinked profile is outside the team.
        if (SessionOrganization.HasValue && staff?.OrganizationId != SessionOrganization)
            throw new NotFoundException();
        if (!patient.Active || patient.IsAnonymized || patient.IsArchived)
            return "A ficha do cliente está inativa ou arquivada.";
        if (!service.Active)
            return "Este serviço já não está ativo.";
        if (!practitioner.Active)
            return "O profissional está inativo.";
        if (staff is { Active: false })
            return "O colaborador está inativo.";
        return null;
    }

    private static void EnsureSeriesSize(IReadOnlyList<DateTimeOffset>? starts)
    {
        if (starts is not { Count: >= 1 and <= MaxSeriesSlots })
            throw new DomainException($"Indique entre 1 e {MaxSeriesSlots} horários para a série.");
    }

    private static bool[] SeriesOverlaps(IReadOnlyList<DateTimeOffset> starts, int busyMinutes)
    {
        // All slots share a patient and service. Equipment cleanup can extend the blocking interval.
        var count = Math.Min(starts.Count, MaxSeriesSlots);
        var overlaps = new bool[count];
        var busy = TimeSpan.FromMinutes(busyMinutes);
        for (var i = 0; i < count; i++)
        for (var j = 0; j < i && j < count; j++)
        {
            if ((starts[i] - starts[j]).Duration() < busy)
                overlaps[i] = overlaps[j] = true;
        }
        return overlaps;
    }

    private Task<string?> BookingConflictAsync(
        BookingParticipants participants,
        DateTimeOffset start,
        DateTimeOffset end,
        int cleanup,
        CancellationToken ct,
        bool ownAgendaOnly = false
    )
    {
        var (patient, service, practitioner, staff) = participants;
        var clinic = practitioner.ClinicId;
        var busyUntil = end.AddMinutes(cleanup);
        var earliest = start.AddMinutes(-Rules.MaxDurationMinutes - Equipment.MaxCleanupMinutes);
        // Bound each lookup independently. The series can contain widely separated dates.
        var reasons = db
            .Appointments.AsNoTracking()
            .Where(x =>
                !x.PendingApproval
                && (
                    x.Status == AppointmentStatus.Scheduled
                    || x.Status == AppointmentStatus.Confirmed
                    || x.Status == AppointmentStatus.Completed
                )
                && x.StartsAt > earliest
                && x.StartsAt < busyUntil
                && (
                    x.StartsAt < end
                        && x.EndsAt > start
                        && (
                            x.OrganizationId == patient.OrganizationId && x.PatientId == patient.Id
                            || service.OccupiesPractitioner
                                && x.ClinicId == clinic
                                && x.PractitionerId == practitioner.Id
                                && x.BlocksPractitioner
                        )
                    || service.EquipmentId.HasValue
                        && x.ClinicId == clinic
                        && x.EquipmentId == service.EquipmentId
                        && x.EquipmentBusyUntilUtc > start
                )
            )
            // Own-agenda employees must not enumerate a patient's or machine's cross-clinic schedule.
            .Select(x =>
                x.PatientId == patient.Id && x.StartsAt < end && x.EndsAt > start
                    ? ownAgendaOnly
                        ? SeriesSlotUnavailable
                        : "Este cliente já tem outra marcação neste horário na organização."
                    : x.EquipmentId == service.EquipmentId && x.EquipmentBusyUntilUtc > start
                        ? ownAgendaOnly
                            ? SeriesSlotUnavailable
                            : "A máquina deste serviço já está ocupada neste horário."
                        : "O profissional já tem outra marcação neste horário."
            );
        if (service.OccupiesPractitioner && staff is not null)
        {
            reasons = reasons.Concat(
                StaffConcurrency
                    .Overlapping(db, staff, clinic, start, end)
                    .Select(x => "O colaborador tem outra marcação ou não dispõe do tempo de deslocação.")
            );
        }
        return reasons.FirstOrDefaultAsync(ct);
    }

    public async Task<CreatedAppointmentSeries> AddAppointmentSeriesAsync(
        ClinicContext context,
        AppointmentSeriesPlan plan,
        string key,
        string hash,
        CancellationToken ct
    )
    {
        EnsureSeriesSize(plan.StartsAt);
        if (access?.OwnAgendaOnly == true && plan.PractitionerId != access.PractitionerId)
            throw new NotFoundException();

        var keys = Enumerable.Range(0, plan.StartsAt.Count).Select(i => $"series:{key}#{i}").ToArray();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.AdvisoryLockAsync($"series:{context.ClinicId}:{context.ActorId}:{key}", ct);
        var existing = await ReplaySeriesAsync(context, keys, hash, ct);
        if (existing is not null)
        {
            await transaction.CommitAsync(ct);
            return existing;
        }

        var participants = await LockBookingParticipantsAsync(
            context,
            plan.PatientId,
            plan.ServiceId,
            plan.PractitionerId,
            ct
        );
        if (ParticipantConflict(participants) is string conflict)
            throw new ConflictException(conflict);
        var (patient, service, practitioner, staff) = participants;
        var cleanup = await EquipmentBooking.GetCleanupMinutesAsync(
            db,
            context.ClinicId,
            service.EquipmentId,
            ct
        );
        var duration = plan.DurationMinutes ?? service.DurationMinutes;
        if (SeriesOverlaps(plan.StartsAt, duration + cleanup).Contains(true))
            throw new ConflictException(SeriesOverlap);

        var appointments = new Appointment[keys.Length];
        for (var i = 0; i < appointments.Length; i++)
        {
            var appointment = Appointment.Schedule(
                context.ClinicId,
                patient,
                service,
                practitioner,
                plan.StartsAt[i],
                duration,
                plan.ExpectedPrice,
                plan.AdministrativeNotes
            );
            if (staff is not null)
                appointment.AssignStaff(staff.OrganizationId, staff.Id);
            appointment.SetEquipmentCleanup(cleanup);
            appointments[i] = appointment;
        }
        await ValidateSeriesAsync(context, appointments, staff, ct);
        var usualHours = await db
            .PractitionerAvailability.AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.ClinicId == context.ClinicId && x.PractitionerId == plan.PractitionerId,
                ct
            );
        for (var i = 0; i < appointments.Length; i++)
        {
            if (
                usualHours is not null
                && !usualHours.Allows(appointments[i].StartsAt, appointments[i].EndsAt)
            )
                Audit(context.ClinicId, context.ActorId, "Appointment.OutsideUsualHours", appointments[i].Id);
            StageNewAppointment(context, appointments[i], keys[i], hash);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: "23505" or "23P01" })
        {
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return await ReplaySeriesAsync(context, keys, hash, ct)
                ?? throw new ConflictException(ClinicPersistence.AppointmentConflictMessage(ex));
        }

        var views = await SeriesViewsAsync(context.ClinicId, appointments.Select(a => a.Id).ToArray(), ct);
        await transaction.CommitAsync(ct);
        return new(views, Replayed: false);
    }

    // Same per-booking rules as ValidateNewAppointmentAsync, evaluated once for the whole series:
    // team membership is shared, staff availability is checked in one batched candidate load.
    private async Task ValidateSeriesAsync(
        ClinicContext context,
        IReadOnlyList<Appointment> appointments,
        StaffMember? staff,
        CancellationToken ct
    )
    {
        if (
            SessionOrganization.HasValue
            && !await TeamPractitioners
                .Active(db, context.ClinicId)
                .AnyAsync(x => x.Id == appointments[0].PractitionerId, ct)
        )
            throw new NotFoundException();
        foreach (var pending in appointments.Where(x => x.PendingApproval))
        {
            await ValidatePendingOnlineSlotAsync(context.ClinicId, pending, staff, ct);
        }

        var booked = appointments.Where(x => !x.PendingApproval).ToList();
        if (staff is not null && booked.Count > 0 && booked.Any(x => x.BlocksPractitioner))
            await StaffConcurrency.EnsureAvailableBatchAsync(db, booked, staff, ct);
    }

    private async Task<CreatedAppointmentSeries?> ReplaySeriesAsync(
        ClinicContext context,
        string[] keys,
        string hash,
        CancellationToken ct
    )
    {
        var records = await db
            .IdempotencyRecords.AsNoTracking()
            .Where(x =>
                x.ClinicId == context.ClinicId && x.ActorId == context.ActorId && keys.Contains(x.Key)
            )
            .ToDictionaryAsync(x => x.Key, ct);
        if (records.Count == 0)
            return null;
        if (records.Count != keys.Length || records.Values.Any(record => record.RequestHash != hash))
            throw new ConflictException("Idempotency-Key já usada com dados diferentes.");
        var ids = keys.Select(key => records[key].AppointmentId).ToArray();
        return new(await SeriesViewsAsync(context.ClinicId, ids, ct), Replayed: true);
    }

    private async Task<AppointmentView[]> SeriesViewsAsync(Guid clinic, Guid[] ids, CancellationToken ct)
    {
        var views = await Views(
                db.Appointments.Where(x =>
                    x.ClinicId == clinic
                    && ids.Contains(x.Id)
                    && (access == null || !access.OwnAgendaOnly || x.PractitionerId == access.PractitionerId)
                )
            )
            .ToDictionaryAsync(x => x.Id, ct);
        if (views.Count != ids.Length)
            throw new NotFoundException();
        return ids.Select(id => views[id]).ToArray();
    }
}
