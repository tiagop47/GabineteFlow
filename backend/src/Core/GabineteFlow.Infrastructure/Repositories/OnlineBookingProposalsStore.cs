using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

internal sealed class OnlineBookingProposalsStore(
    ApplicationDbContext db,
    ISlotRepository? slots,
    TimeProvider? clock,
    OnlineBookingPendingRequestsStore pending,
    OnlineBookingPortalStore portal
)
{
    private ISlotRepository Slots => slots ?? new SlotRepository(db, new AgendaAccessContext());

    private DateTimeOffset FreshNow(DateTimeOffset initial)
    {
        return OnlineBookingRepository.FreshNow(clock, initial);
    }

    private Task RequireActiveEstablishmentAsync(Guid clinic, CancellationToken ct)
    {
        return OnlineBookingRepository.RequireActiveEstablishmentAsync(db, clinic, ct);
    }

    private Task<PendingOnlineRequest> ProjectPendingSingleAsync(
        Guid clinic,
        Guid appointmentId,
        CancellationToken ct
    )
    {
        return pending.ProjectPendingSingleAsync(clinic, appointmentId, ct);
    }

    private Task<IReadOnlyList<PendingOnlineRequest>> WithPossibleDuplicatesAsync(
        Guid clinic,
        List<PendingOnlineRequest> items,
        CancellationToken ct
    )
    {
        return pending.WithPossibleDuplicatesAsync(clinic, items, ct);
    }

    private Task<PortalBookingRequest> ProjectPortalRequestAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        return portal.ProjectPortalRequestAsync(target, ownerId, appointmentId, now, ct);
    }

    public Task<OnlineRequestSlotTarget?> GetProposalSlotTargetAsync(
        Guid clinic,
        Guid appointmentId,
        CancellationToken ct
    )
    {
        return db
            .Appointments.AsNoTracking()
            .Where(x => x.ClinicId == clinic && x.Id == appointmentId)
            .Select(x => new OnlineRequestSlotTarget(
                x.ServiceId,
                x.PractitionerId,
                x.EquipmentId,
                x.PendingApproval,
                x.Status,
                x.Origin,
                Appointment.HasPortalRequestOwner(x.PortalRequestOwnerId),
                x.Patient.Active,
                x.Patient.IsAnonymized,
                Appointment.ResolveProposalOfferExpiresAt(
                    x.ProposalStatus,
                    x.ProposalExpiresAt,
                    x.OnlineRequestExpiresAt
                )
            ))
            .SingleOrDefaultAsync(ct);
    }

    public async Task<PendingOnlineRequest> ProposeAsync(
        ClinicContext context,
        Guid appointmentId,
        int version,
        DateTimeOffset proposedStart,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var utcStart = proposedStart.ToUniversalTime();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var staff = await LockStaffProposalScheduleAsync(context.ClinicId, appointmentId, ct);
        now = FreshNow(now);

        var appointment = await LoadProposableRequestAsync(context.ClinicId, appointmentId, version, now, ct);
        var utcEnd = await GetProposedSlotEndAsync(context.ClinicId, appointment, utcStart, now, ct);
        await ValidateProposedSlotAsync(context.ClinicId, appointment, staff, utcStart, utcEnd, ct);
        var isReplacement = appointment.ProposalStatus == AppointmentProposalStatus.Proposed;
        appointment.ProposeAlternative(utcStart, utcEnd, now);
        db.AuditEntries.Add(
            new AuditEntry(
                context.ClinicId,
                context.ActorId,
                isReplacement ? "Appointment.ProposalReplaced" : "Appointment.Proposed",
                appointment.Id,
                now
            )
        );
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }

        var item = await ProjectPendingSingleAsync(context.ClinicId, appointment.Id, ct);
        return (await WithPossibleDuplicatesAsync(context.ClinicId, [item], ct))[0];
    }

    public async Task<PortalBookingRequest> AcceptProposalAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int proposalVersion,
        DateTimeOffset now,
        Func<CancellationToken, Task<bool>> isLicensed,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Before the establishment row share: an establishment edit takes this lock and then that row.
        await AvailabilityRepository.LockClinicAsync(db, target.ClinicId, ct);
        await RequireActiveEstablishmentAsync(target.ClinicId, ct);
        var staff = await LockOwnedProposalScheduleAsync(target, ownerId, appointmentId, ct);
        now = FreshNow(now);
        var (appointment, patient, settings) = await LoadOwnedProposalForAcceptanceAsync(
            target,
            ownerId,
            appointmentId,
            isLicensed,
            ct
        );

        if (!HasAcceptedProposal(appointment, proposalVersion))
        {
            now = await ApplyProposalAcceptanceAsync(
                target.ClinicId,
                appointment,
                patient,
                settings,
                staff,
                proposalVersion,
                now,
                ct
            );
            await SaveAcceptedProposalAsync(target.ClinicId, ownerId, appointment.Id, now, ct);
        }

        // Project while still holding the patient lock so concurrent anonymization cannot race post-commit.
        var accepted = await ProjectPortalRequestAsync(target, ownerId, appointment.Id, now, ct);
        await transaction.CommitAsync(ct);
        return accepted;
    }

    public async Task<PortalBookingRequest> DeclineProposalAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int proposalVersion,
        DateTimeOffset now,
        Func<CancellationToken, Task<bool>> isLicensed,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockProposalDeclineAsync(target, ownerId, appointmentId, ct);
        now = FreshNow(now);

        var appointment = await LoadProposalForDeclineAsync(target, ownerId, appointmentId, ct);
        await RequireProposalDeclineAccessAsync(target, appointment.PatientId, isLicensed, ct);
        if (!HasDeclinedProposal(appointment, proposalVersion))
        {
            now = ValidateProposalDecline(appointment, proposalVersion, now);
            await SaveDeclinedProposalAsync(
                target,
                ownerId,
                appointmentId,
                proposalVersion,
                appointment.Version,
                now,
                ct
            );
        }

        // Project while still holding the patient lock so concurrent anonymization cannot race post-commit.
        var declined = await ProjectPortalRequestAsync(target, ownerId, appointment.Id, now, ct);
        await transaction.CommitAsync(ct);
        return declined;
    }

    private async Task<StaffMember?> LockStaffProposalScheduleAsync(
        Guid clinic,
        Guid appointmentId,
        CancellationToken ct
    )
    {
        await AvailabilityRepository.LockClinicAsync(db, clinic, ct);
        var (_, staff) = await AppointmentScheduleLocks.AcquireAsync(
            db,
            clinic,
            db.Appointments.AsNoTracking().Where(x => x.ClinicId == clinic && x.Id == appointmentId),
            AppointmentScheduleOperation.ProposeOrAccept,
            ct
        );
        return staff;
    }

    private async Task<Appointment> LoadProposableRequestAsync(
        Guid clinic,
        Guid appointmentId,
        int version,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var appointment =
            await db.Appointments.SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Id == appointmentId, ct)
            ?? throw new NotFoundException();
        var patient =
            await db
                .Patients.AsNoTracking()
                .SingleOrDefaultAsync(
                    x => x.OrganizationId == appointment.OrganizationId && x.Id == appointment.PatientId,
                    ct
                )
            ?? throw new NotFoundException();

        var effectiveExpiresAt = appointment.EffectiveRequestExpiresAt;
        if (
            (appointment.PendingApproval && (!effectiveExpiresAt.HasValue || effectiveExpiresAt.Value <= now))
            || appointment.ProposalStatus == AppointmentProposalStatus.Expired
        )
        {
            throw new ConflictException(
                "Este pedido expirou. Contacte o cliente para combinar outro horário."
            );
        }

        if (appointment.Version != version)
        {
            throw new StaleVersionException();
        }

        if (
            appointment.Origin != "Online"
            || !appointment.PendingApproval
            || appointment.Status != AppointmentStatus.Scheduled
        )
        {
            throw new ConflictException("Este pedido já não aceita contrapropostas.");
        }

        if (!Appointment.HasPortalRequestOwner(appointment.PortalRequestOwnerId) || patient.IsAnonymized)
        {
            throw new ConflictException(
                "Apenas pedidos associados à Área de cliente aceitam contrapropostas."
            );
        }

        if (!patient.Active)
        {
            throw new ConflictException("O cliente encontra-se inativo ou anonimizado.");
        }

        return appointment;
    }

    private async Task<DateTimeOffset> GetProposedSlotEndAsync(
        Guid clinic,
        Appointment appointment,
        DateTimeOffset utcStart,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var settings = await db
            .OnlineBookingSettings.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == clinic, ct);
        if (settings is null || !settings.Enabled)
        {
            throw new ConflictException("A marcação online não está ativa neste gabinete.");
        }

        if (!settings.ServiceIds.Contains(appointment.ServiceId))
        {
            throw new ConflictException("Este serviço já não está disponível para marcação online.");
        }

        var (earliest, latest) = OnlineBookingSlotHelper.Window(settings, now);
        if (OnlineBookingSlotHelper.Align(utcStart, OnlineBookingService.StepMinutes) != utcStart)
        {
            throw new DomainException("Escolha um horário em intervalos de 15 minutos.");
        }

        var service = await db
            .Services.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Id == appointment.ServiceId && x.Active, ct);
        if (service is null)
        {
            throw new ConflictException("Este serviço já não está ativo.");
        }

        if (service.EquipmentId != appointment.EquipmentId)
        {
            throw new ConflictException("A máquina associada a este serviço foi alterada.");
        }

        var utcEnd = utcStart.AddMinutes(service.DurationMinutes);
        if (utcStart < earliest || utcEnd > latest)
        {
            throw new ConflictException("Esse horário está fora da janela configurada para marcação online.");
        }

        return utcEnd;
    }

    private async Task ValidateProposedSlotAsync(
        Guid clinic,
        Appointment appointment,
        StaffMember? staff,
        DateTimeOffset utcStart,
        DateTimeOffset utcEnd,
        CancellationToken ct
    )
    {
        await EquipmentBooking.GetCleanupMinutesAsync(db, clinic, appointment.EquipmentId, ct);
        await EnsureProposalPractitionerActiveAsync(clinic, appointment.PractitionerId, ct);
        if (staff is { Active: false })
        {
            throw new ConflictException("O colaborador está inativo.");
        }

        if (!await HasPublishedProposalHoursAsync(clinic, appointment.PractitionerId, ct))
        {
            throw new ConflictException("O profissional não tem horário publicado para marcação online.");
        }

        await EnsurePublishedSlotAvailableAsync(clinic, appointment, utcStart, utcEnd, ct);
        if (
            await db
                .Appointments.AsNoTracking()
                .AnyAsync(
                    x =>
                        !x.PendingApproval
                        && x.OrganizationId == appointment.OrganizationId
                        && x.PatientId == appointment.PatientId
                        && x.Id != appointment.Id
                        && (
                            x.Status == AppointmentStatus.Scheduled
                            || x.Status == AppointmentStatus.Confirmed
                            || x.Status == AppointmentStatus.Completed
                        )
                        && x.StartsAt < utcEnd
                        && x.EndsAt > utcStart,
                    ct
                )
        )
        {
            throw new ConflictException("Este cliente já tem outra marcação neste horário na organização.");
        }
    }

    private async Task<StaffMember?> LockOwnedProposalScheduleAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        CancellationToken ct
    )
    {
        var (_, staff) = await AppointmentScheduleLocks.AcquireAsync(
            db,
            target.ClinicId,
            OwnedProposalAppointments(target, ownerId, appointmentId),
            AppointmentScheduleOperation.ProposeOrAccept,
            ct
        );
        return staff;
    }

    private async Task<(
        Appointment Appointment,
        Patient Patient,
        OnlineBookingSettings Settings
    )> LoadOwnedProposalForAcceptanceAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        Func<CancellationToken, Task<bool>> isLicensed,
        CancellationToken ct
    )
    {
        // Revalidate ownership, anonymization, license and page state under locks.
        var appointment = await PortalProposalAppointments(target, appointmentId).SingleOrDefaultAsync(ct);
        if (appointment is null || appointment.PortalRequestOwnerId != ownerId)
        {
            throw new NotFoundException();
        }

        var patient = await db
            .Patients.AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.OrganizationId == target.OrganizationId && x.Id == appointment.PatientId,
                ct
            );
        if (patient is null || patient.IsAnonymized)
        {
            throw new NotFoundException();
        }

        if (!await isLicensed(ct))
        {
            throw new NotFoundException();
        }

        var settings = await db
            .OnlineBookingSettings.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == target.ClinicId, ct);
        if (settings is null || !settings.Enabled)
        {
            throw new NotFoundException();
        }

        return (appointment, patient, settings);
    }

    private static bool HasAcceptedProposal(Appointment appointment, int proposalVersion)
    {
        return appointment.ProposalStatus == AppointmentProposalStatus.Accepted
            && appointment.ProposalVersion == proposalVersion
            && appointment.ProposalActor == "Patient"
            && !appointment.PendingApproval;
    }

    private async Task<DateTimeOffset> ApplyProposalAcceptanceAsync(
        Guid clinic,
        Appointment appointment,
        Patient patient,
        OnlineBookingSettings settings,
        StaffMember? staff,
        int proposalVersion,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var (proposedStart, proposedEnd) = GetAcceptableProposalInterval(appointment, proposalVersion, now);
        if (!patient.Active)
        {
            throw new ConflictException("A ficha do cliente encontra-se inativa.");
        }

        var cleanupMinutes = await GetProposalAcceptanceCleanupAsync(
            clinic,
            appointment,
            settings,
            proposedEnd - proposedStart,
            ct
        );
        await EnsureProposalPractitionerActiveAsync(clinic, appointment.PractitionerId, ct);
        if (staff is not null)
        {
            if (!staff.Active)
            {
                throw new ConflictException("O colaborador está inativo.");
            }

            appointment.AssignStaff(staff.OrganizationId, staff.Id);
        }

        if (!await HasPublishedProposalHoursAsync(clinic, appointment.PractitionerId, ct))
        {
            throw new ConflictException("A disponibilidade publicada mudou. Escolha outro horário.");
        }

        await EnsurePublishedSlotAvailableAsync(clinic, appointment, proposedStart, proposedEnd, ct);

        now = FreshNow(now);
        if (appointment.ProposalExpiresAt!.Value <= now || proposedStart <= now)
        {
            throw new ConflictException("O prazo desta proposta terminou.");
        }

        appointment.AcceptProposal(proposalVersion, now);
        appointment.SetEquipmentCleanup(cleanupMinutes);
        if (staff is not null)
        {
            await StaffConcurrency.EnsureAvailableAsync(db, appointment, staff, ct);
            now = FreshNow(now);
            if (appointment.ProposalExpiresAt!.Value <= now || proposedStart <= now)
            {
                throw new ConflictException("O prazo desta proposta terminou.");
            }
        }

        return now;
    }

    private static (DateTimeOffset Start, DateTimeOffset End) GetAcceptableProposalInterval(
        Appointment appointment,
        int proposalVersion,
        DateTimeOffset now
    )
    {
        if (
            !appointment.PendingApproval
            || appointment.Status != AppointmentStatus.Scheduled
            || appointment.ProposalStatus != AppointmentProposalStatus.Proposed
        )
        {
            throw new ConflictException("Esta proposta já não pode ser aceite.");
        }

        if (appointment.ProposalVersion != proposalVersion)
        {
            throw new ConflictException("Esta proposta foi substituída por outra mais recente.");
        }

        if (
            !appointment.ProposedStartsAt.HasValue
            || !appointment.ProposedEndsAt.HasValue
            || !appointment.ProposalExpiresAt.HasValue
        )
        {
            throw new ConflictException("Esta proposta já não pode ser aceite.");
        }

        var proposedStart = appointment.ProposedStartsAt.Value;
        var proposedEnd = appointment.ProposedEndsAt.Value;
        if (appointment.ProposalExpiresAt.Value <= now || proposedStart <= now)
        {
            throw new ConflictException("O prazo desta proposta terminou.");
        }

        return (proposedStart, proposedEnd);
    }

    private async Task<int> GetProposalAcceptanceCleanupAsync(
        Guid clinic,
        Appointment appointment,
        OnlineBookingSettings settings,
        TimeSpan proposedDuration,
        CancellationToken ct
    )
    {
        if (!settings.ServiceIds.Contains(appointment.ServiceId))
        {
            throw new ConflictException("Este serviço já não está disponível para marcação online.");
        }

        var service = await db
            .Services.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == clinic && x.Id == appointment.ServiceId && x.Active, ct);
        if (service is null)
        {
            throw new ConflictException("Este serviço já não está ativo.");
        }

        if (service.EquipmentId != appointment.EquipmentId)
        {
            throw new ConflictException("As condições do serviço foram alteradas. Escolha outro horário.");
        }

        if (proposedDuration != TimeSpan.FromMinutes(service.DurationMinutes))
        {
            throw new ConflictException("A duração do serviço foi alterada. Escolha outro horário.");
        }

        return await EquipmentBooking.GetCleanupMinutesAsync(db, clinic, appointment.EquipmentId, ct);
    }

    private async Task SaveAcceptedProposalAsync(
        Guid clinic,
        string ownerId,
        Guid appointmentId,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        db.AuditEntries.Add(
            new AuditEntry(clinic, ownerId, "Appointment.ProposalAccepted", appointmentId, now)
        );
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Esta proposta foi alterada concorrentemente. Atualize o estado.");
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23P01" })
        {
            throw new ConflictException(ProposalConflictMessage(ex));
        }
    }

    private Task<(Appointment Appointment, StaffMember? Staff)> LockProposalDeclineAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        CancellationToken ct
    )
    {
        return AppointmentScheduleLocks.AcquireAsync(
            db,
            target.ClinicId,
            OwnedProposalAppointments(target, ownerId, appointmentId),
            AppointmentScheduleOperation.DeclineProposal,
            ct
        );
    }

    private async Task<ProposalDeclineState> LoadProposalForDeclineAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        CancellationToken ct
    )
    {
        var appointment = await PortalProposalAppointments(target, appointmentId)
            .AsNoTracking()
            .Select(x => new ProposalDeclineState(
                x.Id,
                x.PatientId,
                x.PortalRequestOwnerId,
                x.PendingApproval,
                x.Status,
                x.Version,
                x.ProposalStatus,
                x.ProposalVersion,
                x.ProposalExpiresAt,
                x.ProposalActor
            ))
            .SingleOrDefaultAsync(ct);
        if (appointment is null || appointment.PortalRequestOwnerId != ownerId)
        {
            throw new NotFoundException();
        }

        return appointment;
    }

    private async Task RequireProposalDeclineAccessAsync(
        PublicBookingTarget target,
        Guid patientId,
        Func<CancellationToken, Task<bool>> isLicensed,
        CancellationToken ct
    )
    {
        var patient = await db
            .Patients.AsNoTracking()
            .Where(x => x.OrganizationId == target.OrganizationId && x.Id == patientId)
            .Select(x => new { x.IsAnonymized })
            .SingleOrDefaultAsync(ct);
        if (patient is null || patient.IsAnonymized)
        {
            throw new NotFoundException();
        }

        if (!await isLicensed(ct))
        {
            throw new NotFoundException();
        }

        var publicAccess = await (
            from settings in db.OnlineBookingSettings.AsNoTracking()
            join profile in db.PublicProfiles.AsNoTracking()
                on settings.ClinicId equals profile.ClinicId
                into profiles
            from profile in profiles.DefaultIfEmpty()
            where
                settings.ClinicId == target.ClinicId
                && (settings.Enabled || (profile != null && profile.PagePublished == true))
            select settings.ClinicId
        ).AnyAsync(ct);
        if (!publicAccess)
        {
            throw new NotFoundException();
        }
    }

    private static bool HasDeclinedProposal(ProposalDeclineState appointment, int proposalVersion)
    {
        return appointment.ProposalStatus == AppointmentProposalStatus.Declined
            && appointment.ProposalVersion == proposalVersion
            && appointment.ProposalActor == "Patient"
            && !appointment.PendingApproval
            && appointment.Status == AppointmentStatus.Cancelled;
    }

    private DateTimeOffset ValidateProposalDecline(
        ProposalDeclineState appointment,
        int proposalVersion,
        DateTimeOffset now
    )
    {
        if (
            !appointment.PendingApproval
            || appointment.Status != AppointmentStatus.Scheduled
            || appointment.ProposalStatus != AppointmentProposalStatus.Proposed
        )
        {
            throw new ConflictException("Esta proposta já não pode ser recusada.");
        }

        if (appointment.ProposalVersion != proposalVersion)
        {
            throw new ConflictException("Esta proposta foi substituída por outra mais recente.");
        }

        now = FreshNow(now);
        if (!appointment.ProposalExpiresAt.HasValue || appointment.ProposalExpiresAt.Value <= now)
        {
            throw new ConflictException("O prazo desta proposta terminou.");
        }

        return now;
    }

    private async Task SaveDeclinedProposalAsync(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId,
        int proposalVersion,
        int appointmentVersion,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        // Conditional bulk update avoids EF cancellation notification hooks and arbitrates expiry races.
        var updated = await db
            .Appointments.Where(x =>
                x.ClinicId == target.ClinicId
                && x.OrganizationId == target.OrganizationId
                && x.Id == appointmentId
                && x.PortalRequestOwnerId == ownerId
                && x.PendingApproval
                && x.Status == AppointmentStatus.Scheduled
                && x.ProposalStatus == AppointmentProposalStatus.Proposed
                && x.ProposalVersion == proposalVersion
                && x.ProposalExpiresAt > now
                && x.Version == appointmentVersion
            )
            .ExecuteUpdateAsync(
                set =>
                    set.SetProperty(x => x.PendingApproval, false)
                        .SetProperty(x => x.Status, AppointmentStatus.Cancelled)
                        .SetProperty(x => x.ProposalStatus, AppointmentProposalStatus.Declined)
                        .SetProperty(x => x.ProposalActor, "Patient")
                        .SetProperty(x => x.Version, x => x.Version + 1),
                ct
            );
        if (updated != 1)
        {
            throw new ConflictException("Esta proposta foi alterada concorrentemente ou expirou.");
        }

        db.AuditEntries.Add(
            new AuditEntry(target.ClinicId, ownerId, "Appointment.ProposalDeclined", appointmentId, now)
        );
        await db.SaveChangesAsync(ct);
    }

    private IQueryable<Appointment> PortalProposalAppointments(PublicBookingTarget target, Guid appointmentId)
    {
        return db.Appointments.Where(x =>
            x.ClinicId == target.ClinicId
            && x.OrganizationId == target.OrganizationId
            && x.Id == appointmentId
            && x.Origin == "Online"
        );
    }

    private IQueryable<Appointment> OwnedProposalAppointments(
        PublicBookingTarget target,
        string ownerId,
        Guid appointmentId
    )
    {
        return PortalProposalAppointments(target, appointmentId)
            .AsNoTracking()
            .Where(x => x.PortalRequestOwnerId == ownerId);
    }

    private async Task EnsureProposalPractitionerActiveAsync(
        Guid clinic,
        Guid practitionerId,
        CancellationToken ct
    )
    {
        if (!await TeamPractitioners.Active(db, clinic).AnyAsync(x => x.Id == practitionerId, ct))
        {
            throw new ConflictException("O profissional já não está disponível para marcação online.");
        }
    }

    private Task<bool> HasPublishedProposalHoursAsync(Guid clinic, Guid practitionerId, CancellationToken ct)
    {
        return db.PractitionerAvailability.AnyAsync(
            x =>
                x.ClinicId == clinic
                && x.PractitionerId == practitionerId
                && x.Enforced
                && x.WindowsJson != "[]",
            ct
        );
    }

    private async Task EnsurePublishedSlotAvailableAsync(
        Guid clinic,
        Appointment appointment,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken ct
    )
    {
        SlotSearchResult result;
        try
        {
            result = await Slots.SearchForAppointmentAsync(
                clinic,
                appointment,
                start,
                end,
                OnlineBookingService.StepMinutes,
                ct,
                withinSingleClinicDay: true
            );
        }
        catch (NotFoundException)
        {
            throw new ConflictException("Este horário deixou de estar disponível. Escolha outro.");
        }

        if (!result.Items.Any(slot => slot.StartsAt == start && slot.EndsAt == end))
        {
            throw new ConflictException("Esse horário acabou de ser ocupado ou deixou de estar disponível.");
        }
    }

    private static string ProposalConflictMessage(DbUpdateException exception)
    {
        return (exception.InnerException as PostgresException)?.ConstraintName switch
        {
            "appointment_patient_overlap" =>
                "Já tem outra marcação neste horário na organização. Escolha outro horário.",
            "appointment_practitioner_overlap" or "appointment_staff_overlap" =>
                "Este horário acabou de ser ocupado. Escolha outro horário.",
            "appointment_equipment_overlap" => "A máquina deste serviço já está ocupada neste horário.",
            _ => "Este horário acabou de ser ocupado. Escolha outro horário.",
        };
    }

    private sealed record ProposalDeclineState(
        Guid Id,
        Guid PatientId,
        string? PortalRequestOwnerId,
        bool PendingApproval,
        AppointmentStatus Status,
        int Version,
        AppointmentProposalStatus ProposalStatus,
        int ProposalVersion,
        DateTimeOffset? ProposalExpiresAt,
        string? ProposalActor
    );
}
