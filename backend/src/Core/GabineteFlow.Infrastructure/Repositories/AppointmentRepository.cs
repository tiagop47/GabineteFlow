using System.Globalization;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Mappers;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Domain.Security;
using GabineteFlow.Persistence.Postgres;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed partial class AppointmentRepository(
    ApplicationDbContext db,
    TimeProvider clock,
    AgendaAccessContext? access = null,
    ICallerContextAccessor? caller = null,
    AppointmentConfirmationOptions? confirmation = null
) : IAppointmentRepository
{
    private readonly ClinicOrganizationScope scope = new(db, caller);

    private bool CanAuthorizeClinicalAccess => caller?.CanAuthorizeClinicalAccess == true;

    private Guid? SessionOrganization => scope.SessionOrganization;

    private IQueryable<Patient> OrganizationPatients(Guid clinic) => scope.Patients(clinic);

    private void Audit(Guid clinic, string actor, string action, Guid resource) =>
        ClinicRepositorySupport.Audit(db, clock, clinic, actor, action, resource);

    private Task Save(CancellationToken ct) => ClinicRepositorySupport.SaveAsync(db, ct);

    public Task<Patient?> GetPatientAsync(Guid clinic, Guid id, CancellationToken ct) =>
        OrganizationPatients(clinic).AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);

    public Task<Service?> GetServiceAsync(Guid clinic, Guid id, CancellationToken ct) =>
        db.Services.AsNoTracking().SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Id == id, ct);

    public Task<Practitioner?> GetPractitionerAsync(Guid clinic, Guid id, CancellationToken ct) =>
        db.Practitioners.AsNoTracking().SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Id == id, ct);

    public async Task<CreatedAppointment?> ReplayAsync(
        ClinicContext context,
        string key,
        string hash,
        CancellationToken ct
    )
    {
        var record = await db
            .IdempotencyRecords.AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.ClinicId == context.ClinicId && x.ActorId == context.ActorId && x.Key == key,
                ct
            );
        if (record is null)
            return null;
        if (record.RequestHash != hash)
            throw new ConflictException("Idempotency-Key já usada com dados diferentes.");
        return new(
            await GetAppointmentAsync(context.ClinicId, record.AppointmentId, ct)
                ?? throw new NotFoundException(),
            true
        );
    }

    public async Task<CreatedAppointment> AddAppointmentAsync(
        ClinicContext context,
        Guid patientId,
        Guid serviceId,
        Guid practitionerId,
        string key,
        string hash,
        Func<Patient, Service, Practitioner, Appointment> build,
        CancellationToken ct
    )
    {
        if (access?.OwnAgendaOnly == true && practitionerId != access.PractitionerId)
            throw new NotFoundException();
        // An outer use case may atomically consume a waitlist entry with this booking.
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        // Serialize retries of the same intention across API instances. Otherwise concurrent
        // inserts can deadlock between the exclusion constraints and the idempotency index.
        await db.Database.AdvisoryLockAsync($"{context.ClinicId}:{context.ActorId}:{key}", ct);
        var existing = await ReplayAsync(context, key, hash, ct);
        if (existing is not null)
        {
            if (transaction is not null)
                await transaction.CommitAsync(ct);
            return existing;
        }
        var (patient, service, practitioner, staff) = await LockBookingParticipantsAsync(
            context,
            patientId,
            serviceId,
            practitionerId,
            ct
        );
        var appointment = build(patient, service, practitioner);
        if (staff is not null)
            appointment.AssignStaff(staff.OrganizationId, staff.Id);
        appointment.SetEquipmentCleanup(
            await EquipmentBooking.GetCleanupMinutesAsync(db, context.ClinicId, appointment.EquipmentId, ct)
        );
        await ValidateNewAppointmentAsync(context.ClinicId, appointment, staff, ct);
        await AuditOutsideUsualHoursAsync(context, appointment, ct);
        StageNewAppointment(context, appointment, key, hash);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: "23505" or "23P01" })
        {
            if (transaction is null)
                throw new ConflictException(ClinicPersistence.AppointmentConflictMessage(ex));
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var replay = await ReplayAsync(context, key, hash, ct);
            if (replay is not null)
                return replay;
            throw new ConflictException(ClinicPersistence.AppointmentConflictMessage(ex));
        }
        if (transaction is not null)
            await transaction.CommitAsync(ct);
        return new(
            await GetAppointmentAsync(context.ClinicId, appointment.Id, ct) ?? throw new NotFoundException(),
            false
        );
    }

    private sealed record BookingParticipants(
        Patient Patient,
        Service Service,
        Practitioner Practitioner,
        StaffMember? Staff
    );

    private async Task<BookingParticipants> LockBookingParticipantsAsync(
        ClinicContext context,
        Guid patientId,
        Guid serviceId,
        Guid practitionerId,
        CancellationToken ct
    )
    {
        // Global lock order: clinic-schedule -> practitioner → service → equipment → staff → patient (→ message-privacy on save).
        await AvailabilityRepository.LockClinicAsync(db, context.ClinicId, ct);
        await AvailabilityRepository.LockAsync(db, context.ClinicId, practitionerId, ct);
        await AvailabilityRepository.LockServiceAsync(db, context.ClinicId, serviceId, ct);
        var service = await GetServiceAsync(context.ClinicId, serviceId, ct) ?? throw new NotFoundException();
        await AvailabilityRepository.LockEquipmentAsync(db, context.ClinicId, service.EquipmentId, ct);
        var staff = await StaffConcurrency.ResolveAndLockAsync(db, context.ClinicId, practitionerId, ct);
        await AvailabilityRepository.LockPatientAsync(db, context.ClinicId, patientId, ct);

        var patient = await GetPatientAsync(context.ClinicId, patientId, ct) ?? throw new NotFoundException();
        var practitioner =
            await GetPractitionerAsync(context.ClinicId, practitionerId, ct) ?? throw new NotFoundException();
        return new(patient, service, practitioner, staff);
    }

    private async Task ValidateNewAppointmentAsync(
        Guid clinic,
        Appointment appointment,
        StaffMember? staff,
        CancellationToken ct
    )
    {
        // Recheck under locks: team links, practitioner or staff status may have changed concurrently.
        if (
            SessionOrganization.HasValue
            && !await TeamPractitioners
                .Active(db, clinic)
                .AnyAsync(x => x.Id == appointment.PractitionerId, ct)
        )
            throw new NotFoundException();
        if (appointment.PendingApproval)
        {
            await ValidatePendingOnlineSlotAsync(clinic, appointment, staff, ct);
            return;
        }
        if (staff is not null)
        {
            if (!staff.Active)
                throw new ConflictException("O colaborador está inativo.");
            await StaffConcurrency.EnsureAvailableAsync(db, appointment, staff, ct);
        }
    }

    // Revalidate the chosen online slot once practitioner, service, equipment and staff locks are held,
    // so concurrent service edits, machine cleanup changes or cross-clinic bookings cannot leave an
    // unapprovable PendingApproval request behind.
    private async Task ValidatePendingOnlineSlotAsync(
        Guid clinic,
        Appointment appointment,
        StaffMember? staff,
        CancellationToken ct
    )
    {
        if (!await TeamPractitioners.Active(db, clinic).AnyAsync(x => x.Id == appointment.PractitionerId, ct))
            throw new ConflictException("O profissional já não está disponível para marcação online.");
        if (staff is { Active: false })
            throw new ConflictException("O colaborador está inativo.");

        // Recheck the booking window and service eligibility under the schedule locks: settings may
        // have changed between the public slot search and this commit.
        var settings = await db
            .OnlineBookingSettings.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == clinic, ct);
        if (settings is null || !settings.Enabled)
            throw new ConflictException("A marcação online não está ativa neste gabinete.");
        if (!settings.ServiceIds.Contains(appointment.ServiceId))
            throw new ConflictException("Este serviço já não está disponível para marcação online.");
        var (earliest, latest) = OnlineBookingSlotHelper.Window(settings, clock.GetUtcNow());
        if (appointment.StartsAt < earliest || appointment.EndsAt > latest)
            throw new ConflictException("Esse horário está fora da janela configurada para marcação online.");
        if (
            OnlineBookingSlotHelper.Align(appointment.StartsAt, OnlineBookingService.StepMinutes)
            != appointment.StartsAt
        )
            throw new DomainException("Escolha um horário em intervalos de 15 minutos.");

        if (
            !await db.PractitionerAvailability.AnyAsync(
                x =>
                    x.ClinicId == clinic
                    && x.PractitionerId == appointment.PractitionerId
                    && x.Enforced
                    && x.WindowsJson != "[]",
                ct
            )
        )
            throw new ConflictException("Esse horário acabou de ser ocupado. Escolha outro.");

        SlotSearchResult found;
        try
        {
            found = await new SlotRepository(db, new AgendaAccessContext()).SearchForAppointmentAsync(
                clinic,
                appointment,
                appointment.StartsAt,
                appointment.EndsAt,
                OnlineBookingService.StepMinutes,
                ct,
                withinSingleClinicDay: true
            );
        }
        catch (NotFoundException)
        {
            throw new ConflictException("Esse horário acabou de ser ocupado. Escolha outro.");
        }
        if (
            !found.Items.Any(slot =>
                slot.StartsAt == appointment.StartsAt && slot.EndsAt == appointment.EndsAt
            )
        )
            throw new ConflictException("Esse horário acabou de ser ocupado. Escolha outro.");
    }

    private void StageNewAppointment(ClinicContext context, Appointment appointment, string key, string hash)
    {
        // One transaction for appointment, request identity and audit. Constraints arbitrate concurrent requests.
        if (
            !appointment.PendingApproval
            && CanAuthorizeClinicalAccess
            && !string.Equals(context.ActorId, "public-client", StringComparison.Ordinal)
        )
        {
            appointment.AuthorizeClinicalAccess(initial: true);
            Audit(context.ClinicId, context.ActorId, "Appointment.ClinicalAccessAuthorized", appointment.Id);
        }
        db.Appointments.Add(appointment);
        db.IdempotencyRecords.Add(new(context.ClinicId, context.ActorId, key, hash, appointment.Id));
        Audit(context.ClinicId, context.ActorId, "Appointment.Created", appointment.Id);
    }

    private IQueryable<AppointmentView> Views(IQueryable<Appointment> appointments)
    {
        var now = clock.GetUtcNow();
        var signing = confirmation;
        return from appointment in appointments.AsNoTracking()
            where SessionOrganization == null || appointment.OrganizationId == SessionOrganization
            join patient in db.Patients.AsNoTracking()
                on new { appointment.OrganizationId, Id = appointment.PatientId } equals new
                {
                    patient.OrganizationId,
                    patient.Id,
                }
            join practitioner in db.Practitioners.AsNoTracking()
                on new { appointment.ClinicId, Id = appointment.PractitionerId } equals new
                {
                    practitioner.ClinicId,
                    practitioner.Id,
                }
            orderby appointment.StartsAt, appointment.Id
            select appointment.ToDto(patient.Name, practitioner.Name, signing, now);
    }

    public Task<AppointmentView?> GetAppointmentAsync(Guid clinic, Guid id, CancellationToken ct) =>
        Views(
                db.Appointments.Where(x =>
                    x.ClinicId == clinic
                    && x.Id == id
                    && (access == null || !access.OwnAgendaOnly || x.PractitionerId == access.PractitionerId)
                )
            )
            .SingleOrDefaultAsync(ct);

    public async Task<IReadOnlyList<AppointmentView>> ListAppointmentsAsync(
        Guid clinic,
        DateTimeOffset from,
        DateTimeOffset to,
        Guid? patient,
        CancellationToken ct
    )
    {
        var items = await Views(
                db.Appointments.Where(x =>
                        x.ClinicId == clinic
                        && !x.PendingApproval
                        && (
                            access == null
                            || !access.OwnAgendaOnly
                            || x.PractitionerId == access.PractitionerId
                        )
                        && x.StartsAt < to
                        && x.StartsAt > from.AddMinutes(-GabineteFlow.Domain.Rules.MaxDurationMinutes)
                        && x.EndsAt > from
                        && (patient == null || x.PatientId == patient)
                    )
                    .OrderBy(x => x.StartsAt)
                    .ThenBy(x => x.Id)
                    .Take(5001)
            )
            .ToListAsync(ct);
        if (items.Count > 5000)
            throw new DomainException("Demasiadas marcações. Consulte um intervalo mais curto.");
        return items;
    }

    public async Task<AppointmentView> UpdateAppointmentAsync(
        ClinicContext context,
        Guid id,
        int version,
        Action<Appointment> update,
        string action,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var rescheduling = action == "Appointment.Rescheduled";
        if (rescheduling)
            await AvailabilityRepository.LockClinicAsync(db, context.ClinicId, ct);
        var (appointment, staff) = await AppointmentScheduleLocks.AcquireAsync(
            db,
            context.ClinicId,
            AppointmentForScheduleChange(context.ClinicId, id),
            AppointmentScheduleOperation.Update,
            ct,
            expectedVersion: version
        );
        if (rescheduling)
            await ValidatePatientForReschedulingAsync(appointment, ct);
        var originalInterval = (appointment.StartsAt, appointment.EndsAt);
        var closedProposal = await ApplyAppointmentUpdateAsync(context, appointment, action, update, ct);
        if (!appointment.PendingApproval)
        {
            if (
                staff is not null
                && originalInterval != (appointment.StartsAt, appointment.EndsAt)
                && appointment.Status is AppointmentStatus.Scheduled or AppointmentStatus.Confirmed
            )
                await StaffConcurrency.EnsureAvailableAsync(db, appointment, staff, ct);
            if (rescheduling)
                await AuditOutsideUsualHoursAsync(context, appointment, ct);
        }
        Audit(context.ClinicId, context.ActorId, action, appointment.Id);
        if (closedProposal)
            Audit(context.ClinicId, context.ActorId, "Appointment.ProposalClosed", appointment.Id);
        await Save(ct);
        if (action == "Appointment.Cancelled" && appointment.PaymentRecorded)
            await RestorePackSessionAsync(context, appointment, ct);
        await transaction.CommitAsync(ct);
        return await GetAppointmentAsync(context.ClinicId, id, ct) ?? throw new NotFoundException();
    }

    public async Task<AppointmentView> RescheduleAppointmentAsync(
        ClinicContext context,
        Guid id,
        int version,
        DateTimeOffset startsAt,
        int durationMinutes,
        Guid? practitionerId,
        CancellationToken ct
    )
    {
        if (
            access?.OwnAgendaOnly == true
            && practitionerId is Guid requested
            && requested != access.PractitionerId
        )
            throw new NotFoundException();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AvailabilityRepository.LockClinicAsync(db, context.ClinicId, ct);
        var (appointment, currentStaff, targetStaff) =
            await AppointmentScheduleLocks.AcquireForRescheduleAsync(
                db,
                context.ClinicId,
                AppointmentForScheduleChange(context.ClinicId, id),
                version,
                practitionerId,
                ct
            );
        await ValidatePatientForReschedulingAsync(appointment, ct);
        var cleanupMinutes = await EquipmentBooking.GetCleanupMinutesAsync(
            db,
            context.ClinicId,
            appointment.EquipmentId,
            ct
        );
        var changingPractitioner =
            practitionerId is Guid nextPractitionerId && nextPractitionerId != appointment.PractitionerId;
        var nextPractitioner = changingPractitioner
            ? await ValidateTargetPractitionerAsync(context.ClinicId, practitionerId!.Value, targetStaff, ct)
            : null;
        var activeStaff = changingPractitioner ? targetStaff : currentStaff;
        var originalInterval = (appointment.StartsAt, appointment.EndsAt);

        appointment.Reschedule(startsAt, durationMinutes, nextPractitioner, targetStaff);
        appointment.SetEquipmentCleanup(cleanupMinutes);
        if (!appointment.PendingApproval)
        {
            if (
                activeStaff is not null
                && (changingPractitioner || originalInterval != (appointment.StartsAt, appointment.EndsAt))
                && appointment.Status is AppointmentStatus.Scheduled or AppointmentStatus.Confirmed
            )
                await StaffConcurrency.EnsureAvailableAsync(db, appointment, activeStaff, ct);
            await AuditOutsideUsualHoursAsync(context, appointment, ct);
        }
        Audit(context.ClinicId, context.ActorId, "Appointment.Rescheduled", appointment.Id);
        if (changingPractitioner)
            Audit(context.ClinicId, context.ActorId, "Appointment.PractitionerChanged", appointment.Id);
        await Save(ct);
        await transaction.CommitAsync(ct);
        return await GetAppointmentAsync(context.ClinicId, id, ct) ?? throw new NotFoundException();
    }

    private async Task<Practitioner> ValidateTargetPractitionerAsync(
        Guid clinic,
        Guid practitionerId,
        StaffMember? staff,
        CancellationToken ct
    )
    {
        var practitioner =
            await db
                .Practitioners.AsNoTracking()
                .SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Id == practitionerId, ct)
            ?? throw new NotFoundException();
        if (
            SessionOrganization.HasValue
            && !await TeamPractitioners.Active(db, clinic).AnyAsync(x => x.Id == practitionerId, ct)
        )
            throw new NotFoundException();
        if (staff is not null && !staff.Active)
            throw new ConflictException("O colaborador está inativo.");
        return practitioner;
    }

    private IQueryable<Appointment> AppointmentForScheduleChange(Guid clinic, Guid id) =>
        db.Appointments.Where(x =>
            x.ClinicId == clinic
            && x.Id == id
            && (access == null || !access.OwnAgendaOnly || x.PractitionerId == access.PractitionerId)
        );

    private async Task ValidatePatientForReschedulingAsync(Appointment appointment, CancellationToken ct)
    {
        // Archiving prevents new bookings and approvals. Existing bookings can still be rescheduled.
        if (
            !await db.Patients.AnyAsync(
                x =>
                    x.OrganizationId == appointment.OrganizationId
                    && x.Id == appointment.PatientId
                    && (x.Active || x.ArchivedUtc != null)
                    && !x.IsAnonymized,
                ct
            )
        )
            throw new ConflictException("O cliente encontra-se inativo ou anonimizado.");
    }

    private async Task<bool> ApplyAppointmentUpdateAsync(
        ClinicContext context,
        Appointment appointment,
        string action,
        Action<Appointment> update,
        CancellationToken ct
    )
    {
        var rescheduling = action == "Appointment.Rescheduled";
        var cleanupMinutes = rescheduling
            ? await EquipmentBooking.GetCleanupMinutesAsync(db, context.ClinicId, appointment.EquipmentId, ct)
            : 0;
        if (action == "Appointment.ClinicalAccessAuthorized" && !CanAuthorizeClinicalAccess)
            throw new UnauthorizedAccessException();
        var closingActiveProposal =
            action == "Appointment.Cancelled"
            && appointment.PendingApproval
            && appointment.ProposalStatus == GabineteFlow.Domain.Enums.AppointmentProposalStatus.Proposed;
        if (closingActiveProposal)
        {
            var now = clock.GetUtcNow();
            if (appointment.ProposalExpiresAt <= now || appointment.ProposedStartsAt <= now)
                throw new ConflictException("O prazo desta proposta terminou.");
        }
        update(appointment);
        // Rescheduling takes the machine's current cleanup.
        if (rescheduling)
            appointment.SetEquipmentCleanup(cleanupMinutes);
        return closingActiveProposal;
    }

    private async Task AuditOutsideUsualHoursAsync(
        ClinicContext context,
        Appointment appointment,
        CancellationToken ct
    )
    {
        if (
            !await AvailabilityRepository.IsWithinUsualHoursAsync(
                db,
                context.ClinicId,
                appointment.PractitionerId,
                appointment.StartsAt,
                appointment.EndsAt,
                ct
            )
        )
            Audit(context.ClinicId, context.ActorId, "Appointment.OutsideUsualHours", appointment.Id);
    }

    private async Task RestorePackSessionAsync(
        ClinicContext context,
        Appointment appointment,
        CancellationToken ct
    )
    {
        // An anonymized patient must not regain active pack balance; cancel proceeds without restore.
        if (
            await db.Patients.AnyAsync(
                x =>
                    x.OrganizationId == appointment.OrganizationId
                    && x.Id == appointment.PatientId
                    && x.IsAnonymized,
                ct
            )
        )
            return;

        // The appointment version has been claimed before touching the pack, as in settlement.
        var ledger = db.SessionPackLedgerEntries.Where(x =>
            x.ClinicId == context.ClinicId
            && x.PatientId == appointment.PatientId
            && x.AppointmentId == appointment.Id
        );
        var packId = await ledger
            .Where(x =>
                x.Kind == SessionPackLedgerKind.Consume
                && !ledger.Any(e => e.Kind == SessionPackLedgerKind.Restore)
            )
            .Select(x => (Guid?)x.PackId)
            .SingleOrDefaultAsync(ct);
        if (packId is null)
            return;

        var pack = db.PatientSessionPacks.Where(x =>
            x.ClinicId == context.ClinicId && x.Id == packId && x.PatientId == appointment.PatientId
        );
        var restored = await pack.Where(x => x.ConsumedSessions > 0 && x.VoidedAtUtc == null)
            .ExecuteUpdateAsync(
                set =>
                    set.SetProperty(x => x.RemainingSessions, x => x.RemainingSessions + 1)
                        .SetProperty(x => x.ConsumedSessions, x => x.ConsumedSessions - 1)
                        .SetProperty(x => x.Version, x => x.Version + 1),
                ct
            );
        if (restored != 1)
            throw new ConflictException(
                "Não foi possível devolver a sessão ao pack. Atualize e tente novamente."
            );

        var balance = await pack.Select(x => x.RemainingSessions).SingleAsync(ct);
        var now = clock.GetUtcNow();
        db.SessionPackLedgerEntries.Add(
            SessionPackLedgerEntry.Restore(
                context.ClinicId,
                packId.Value,
                appointment.PatientId,
                appointment.Id,
                balance,
                context.ActorId,
                now
            )
        );
        db.AuditEntries.Add(
            new(context.ClinicId, context.ActorId, "SessionPack.Restored", packId.Value, now)
        );
        appointment.ClearRecordedPayment();
        await Save(ct);
    }

    public async Task<AppointmentView> ApproveOnlineAppointmentAsync(
        ClinicContext context,
        Guid id,
        int version,
        Guid? existingPatientId,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var appointments = AppointmentForScheduleChange(context.ClinicId, id);
        await AvailabilityRepository.LockClinicAsync(db, context.ClinicId, ct);
        await AppointmentScheduleLocks.LockScheduleResourcesAsync(
            db,
            context.ClinicId,
            appointments,
            AppointmentScheduleOperation.Update,
            ct
        );
        var appointment = await appointments.SingleOrDefaultAsync(ct) ?? throw new NotFoundException();
        ValidateOnlineApproval(appointment, version);

        var originalPatientId = appointment.PatientId;
        var switchingPatient = existingPatientId is Guid chosen && chosen != originalPatientId;
        var staff = await StaffConcurrency.ResolveAndLockAsync(db, appointment, ct);
        await AvailabilityRepository.LockPatientsAsync(
            db,
            context.ClinicId,
            originalPatientId,
            switchingPatient ? existingPatientId : null,
            ct
        );
        await SelectOnlineApprovalPatientAsync(
            context.ClinicId,
            appointment,
            switchingPatient ? existingPatientId : null,
            ct
        );
        await EnsureOnlineApprovalHoursAsync(context.ClinicId, appointment, ct);
        await ApplyOnlineApprovalAsync(context, appointment, staff, ct);
        // Flush approval and enforce GiST overlap constraints on the chosen patient before retiring the duplicate.
        await Save(ct);
        if (switchingPatient)
            await RetireOnlineDuplicateAsync(context, appointment, originalPatientId, ct);
        await transaction.CommitAsync(ct);
        return await GetAppointmentAsync(context.ClinicId, id, ct) ?? throw new NotFoundException();
    }

    private void ValidateOnlineApproval(Appointment appointment, int version)
    {
        if (
            (
                appointment.PendingApproval
                || appointment.Status == GabineteFlow.Domain.Enums.AppointmentStatus.Cancelled
            )
            && appointment.EffectiveRequestExpiresAt <= clock.GetUtcNow()
        )
            throw new ConflictException(
                "Este pedido expirou. Contacte o cliente para combinar outro horário."
            );
        if (appointment.Version != version)
            throw new StaleVersionException();
        if (
            !appointment.PendingApproval
            || appointment.Status != GabineteFlow.Domain.Enums.AppointmentStatus.Scheduled
        )
            throw new DomainException("Esta marcação não é um pedido online por aceitar.");
    }

    private async Task SelectOnlineApprovalPatientAsync(
        Guid clinic,
        Appointment appointment,
        Guid? replacementPatientId,
        CancellationToken ct
    )
    {
        // Re-read the target patient inside the transaction under patient lock to prevent approving for an
        // inactive or concurrently anonymized record.
        var targetPatientId = replacementPatientId ?? appointment.PatientId;
        var targetPatient =
            await OrganizationPatients(clinic)
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == targetPatientId, ct)
            ?? throw new NotFoundException();
        if (replacementPatientId.HasValue)
            appointment.UseExistingPatient(targetPatient);
        else if (!targetPatient.Active || targetPatient.IsAnonymized)
            throw new ConflictException("Essa ficha está inativa. Escolha outra.");
    }

    private async Task EnsureOnlineApprovalHoursAsync(
        Guid clinic,
        Appointment appointment,
        CancellationToken ct
    )
    {
        if (
            !await AvailabilityRepository.IsWithinUsualHoursAsync(
                db,
                clinic,
                appointment.PractitionerId,
                appointment.StartsAt,
                appointment.EndsAt,
                ct
            )
        )
            throw new ConflictException("A disponibilidade mudou. Combine outro horário com o cliente.");
    }

    private async Task ApplyOnlineApprovalAsync(
        ClinicContext context,
        Appointment appointment,
        StaffMember? staff,
        CancellationToken ct
    )
    {
        var cleanupMinutes = await EquipmentBooking.GetCleanupMinutesAsync(
            db,
            context.ClinicId,
            appointment.EquipmentId,
            ct
        );
        appointment.ApproveOnlineRequest();
        appointment.SetEquipmentCleanup(cleanupMinutes);
        if (CanAuthorizeClinicalAccess)
        {
            appointment.AuthorizeClinicalAccess(initial: true);
            Audit(context.ClinicId, context.ActorId, "Appointment.ClinicalAccessAuthorized", appointment.Id);
        }
        if (staff is not null)
            await StaffConcurrency.EnsureAvailableAsync(db, appointment, staff, ct);
        Audit(context.ClinicId, context.ActorId, "Appointment.OnlineApproved", appointment.Id);
    }

    private async Task RetireOnlineDuplicateAsync(
        ClinicContext context,
        Appointment appointment,
        Guid originalPatientId,
        CancellationToken ct
    )
    {
        var duplicate = await db.Patients.SingleOrDefaultAsync(
            x => x.OrganizationId == appointment.OrganizationId && x.Id == originalPatientId,
            ct
        );
        if (duplicate is null || !await CanRetireOnlineDuplicateAsync(duplicate, ct))
            return;

        duplicate.Deactivate();
        Audit(context.ClinicId, context.ActorId, "Patient.OnlineDuplicateRetired", originalPatientId);
        await Save(ct);
    }

    private async Task<bool> CanRetireOnlineDuplicateAsync(Patient duplicate, CancellationToken ct)
    {
        if (duplicate is not { Active: true, IsAnonymized: false, CreatedOnline: true })
            return false;

        var organization = duplicate.OrganizationId;
        var patient = duplicate.Id;
        return !await db.Appointments.AnyAsync(
                x => x.OrganizationId == organization && x.PatientId == patient,
                ct
            )
            && !await db.PatientSessionPacks.AnyAsync(
                x => EF.Property<Guid>(x, "OrganizationId") == organization && x.PatientId == patient,
                ct
            )
            && !await db.Sales.AnyAsync(
                x => EF.Property<Guid>(x, "OrganizationId") == organization && x.PatientId == patient,
                ct
            )
            && !await db.CashMovements.AnyAsync(
                x => EF.Property<Guid>(x, "OrganizationId") == organization && x.PatientId == patient,
                ct
            )
            && !await db.ClinicalRecords.AnyAsync(
                x => EF.Property<Guid>(x, "OrganizationId") == organization && x.PatientId == patient,
                ct
            )
            && !await db.AppointmentPreIntakes.AnyAsync(
                x => x.OrganizationId == organization && x.PatientId == patient,
                ct
            )
            && !await db.SigningRequests.AnyAsync(
                x => x.OrganizationId == organization && x.PatientId == patient,
                ct
            )
            && !await db.CustomerReferences.AnyAsync(
                x => EF.Property<Guid>(x, "OrganizationId") == organization && x.PatientId == patient,
                ct
            );
    }
}
